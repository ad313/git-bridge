package core

import (
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sync"
	"time"

	"github.com/google/uuid"
	"golang.org/x/sys/windows"
	_ "modernc.org/sqlite"
)

type Binding struct {
	Path, Identity string
	Empty          bool
}
type Project struct {
	Prepared string
	Card     CardProject
	Name     string
	Binding  Binding
	Roots    map[string][]string
	Tips     map[string]string
	Disabled bool
}
type state struct {
	Inbox              []Snapshot
	Updating           *Update
	Exchange           Ledger
	Role, Device, Pair string
	Public, Peer       []byte
	Projects           []Project
	Pending            *Checkout
}
type Activity struct{ Time, Operation, Project, Result string }
type Device struct {
	Role, Root, Fingerprint, Peer string
	Projects                      []Project
	Activity                      []Activity
}
type Core struct {
	incoming *incoming
	update   *Update
	draft    *draftGBX
	viewer   viewerCache
	mu       sync.Mutex
	db       *sql.DB
	lock     windows.Handle
	root     string
	identity identity
	state    state
	plan     *Checkout
	bindPlan *BindPlan
	cardPlan *Card
}

func Open(root string) (core *Core, err error) {
	root, err = localPath(root)
	if err != nil {
		return nil, err
	}
	if err = os.MkdirAll(root, 0700); err != nil {
		return nil, errors.New("无法创建 V5 数据目录")
	}
	lockPath := filepath.Join(root, "app.lock")
	if _, err = localPath(lockPath); err != nil {
		return nil, err
	}
	lock, err := openHandle(lockPath, windows.GENERIC_READ|windows.GENERIC_WRITE, 0, windows.OPEN_ALWAYS)
	if err != nil {
		return nil, errors.New("此数据目录已被另一实例独占，或目录不可写")
	}
	c := &Core{lock: lock, root: root}
	defer func() {
		if err != nil {
			c.Close()
		}
	}()
	for _, name := range []string{"settings.json", "state.json"} {
		if _, e := os.Lstat(filepath.Join(root, name)); !os.IsNotExist(e) {
			return nil, errors.New("检测到旧版数据。V5 需使用独立目录及新身份，旧身份不能自动迁移")
		}
	}
	for _, name := range []string{"workspace.db", "workspace.db-wal", "workspace.db-shm"} {
		if _, err = localPath(filepath.Join(root, name)); err != nil {
			return nil, err
		}
	}
	c.db, err = sql.Open("sqlite", filepath.Join(root, "workspace.db"))
	if err != nil {
		return nil, errors.New("无法打开 V5 状态库")
	}
	c.db.SetMaxOpenConns(1)
	var version int
	if err = c.db.QueryRow("PRAGMA user_version").Scan(&version); err != nil || version > 1 {
		return nil, errors.New("状态库版本不可用")
	}
	if _, err = c.db.Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;"); err != nil {
		return nil, errors.New("无法配置 V5 状态库")
	}
	if version == 0 {
		if _, err = c.db.Exec("BEGIN; CREATE TABLE IF NOT EXISTS device(id INTEGER PRIMARY KEY CHECK(id=1),body BLOB NOT NULL); CREATE TABLE IF NOT EXISTS activity(id INTEGER PRIMARY KEY,at TEXT NOT NULL,operation TEXT NOT NULL,project TEXT NOT NULL,result TEXT NOT NULL); PRAGMA user_version=1; COMMIT;"); err != nil {
			return nil, errors.New("无法初始化 V5 状态库")
		}
	}
	var body []byte
	switch err = c.db.QueryRow("SELECT body FROM device WHERE id=1").Scan(&body); {
	case errors.Is(err, sql.ErrNoRows):
		err = nil
	case err != nil:
		return nil, errors.New("无法读取 V5 状态")
	default:
		if json.Unmarshal(body, &c.state) != nil || !validID(c.state.Device) || !validID(c.state.Pair) || (c.state.Role != "L" && c.state.Role != "D") {
			return nil, errors.New("V5 状态损坏")
		}
		if err = c.ensureIdentity(); err != nil {
			return nil, err
		}
		if err = c.recoverCheckout(); err != nil {
			return nil, err
		}
	}
	if err = c.restoreOut(); err != nil {
		return nil, err
	}
	c.resumeImport()
	return c, nil
}

func validID(value string) bool {
	id, err := uuid.Parse(value)
	return err == nil && id != uuid.Nil && id.String() == value
}

func (c *Core) Close() {
	c.CancelImport()
	if c.identity.key != 0 {
		freeObject.Call(c.identity.key)
		c.identity = identity{}
	}
	if c.db != nil {
		c.db.Close()
	}
	windows.CloseHandle(c.lock)
}

func (c *Core) ensureIdentity() error {
	if c.identity.key != 0 {
		return nil
	}
	key, err := loadIdentity(c.state.Device, len(c.state.Public) == 0)
	if err != nil {
		return err
	}
	if len(c.state.Public) != 0 && fingerprint(c.state.Public) != fingerprint(key.public) {
		freeObject.Call(key.key)
		return errors.New("本机 CNG 公钥与登记指纹不一致。请恢复原密钥")
	}
	if len(c.state.Public) == 0 {
		next := c.state
		next.Public = key.public
		if err = c.save(next, "初始化身份", "", "完成"); err != nil {
			freeObject.Call(key.key)
			return err
		}
	}
	c.identity = key
	return nil
}

func (c *Core) Initialize(role string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if role != "D" && role != "L" {
		return errors.New("请选择服务端或客户端")
	}
	if c.state.Role != "" {
		if role != c.state.Role {
			return errors.New("角色已经固定，请用独立配置另行初始化")
		}
		return c.ensureIdentity()
	}
	next := state{Role: role, Device: uuid.NewString(), Pair: uuid.NewString(), Projects: []Project{}}
	if err := c.save(next, "", "", ""); err != nil {
		return err
	}
	return c.ensureIdentity()
}

func (c *Core) save(next state, op, project, result string) error {
	return c.saveBatch(next, op, project, result, nil)
}
func (c *Core) saveBatch(next state, op, project, result string, d *draftGBX) error {
	body, err := json.Marshal(next)
	if err != nil {
		return errors.New("无法编码状态")
	}
	tx, err := c.db.Begin()
	if err != nil {
		return errors.New("无法启动本机事务")
	}
	defer tx.Rollback()
	if d != nil {
		if _, err = tx.Exec("INSERT INTO originals VALUES(?,?)", d.Manifest.Package, d.raw); err != nil {
			return errors.New("无法保存原件，请检查磁盘空间")
		}
	}
	if _, err = tx.Exec("INSERT INTO device(id,body) VALUES(1,?) ON CONFLICT(id) DO UPDATE SET body=excluded.body", body); err != nil {
		return errors.New("无法保存本机事务")
	}
	if op != "" {
		if _, err = tx.Exec("INSERT INTO activity(at,operation,project,result) VALUES(?,?,?,?)", time.Now().Format(time.RFC3339), op, project, result); err != nil {
			return errors.New("无法保存操作记录")
		}
	}
	if err = tx.Commit(); err != nil {
		return errors.New("无法确认本机事务，请重启复核")
	}
	c.state = next
	return nil
}

func (c *Core) Device() (Device, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	view := Device{Role: c.state.Role, Root: c.root, Fingerprint: fingerprint(c.state.Public), Peer: fingerprint(c.state.Peer), Projects: append([]Project{}, c.state.Projects...), Activity: []Activity{}}
	rows, err := c.db.Query("SELECT at,operation,project,result FROM activity ORDER BY id DESC LIMIT 200")
	if err != nil {
		return view, errors.New("无法读取操作记录")
	}
	defer rows.Close()
	for rows.Next() {
		var row Activity
		if err = rows.Scan(&row.Time, &row.Operation, &row.Project, &row.Result); err != nil {
			return view, errors.New("无法读取操作记录")
		}
		view.Activity = append(view.Activity, row)
	}
	if rows.Err() != nil {
		return view, errors.New("无法读取操作记录")
	}
	return view, nil
}

func (c *Core) project(id string) (Project, int, error) {
	for index, project := range c.state.Projects {
		if project.Card.ID == id {
			return project, index, nil
		}
	}
	return Project{}, -1, fmt.Errorf("项目未授权或已移除")
}

func (c *Core) replace(index int, project Project, op string) error {
	next := c.state
	next.Projects = append([]Project{}, next.Projects...)
	next.Projects[index] = project
	return c.save(next, op, project.Card.ID, "完成")
}
