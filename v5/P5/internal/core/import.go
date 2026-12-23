package core

import (
	"archive/zip"
	"bytes"
	"context"
	"errors"
	"fmt"
	"github.com/google/uuid"
	"golang.org/x/sys/windows"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
)

type Snapshot struct {
	Snippets                                                                         map[string]string
	ID, Package, Project, Name, Branch, Local, Tip, Status, Result, Dir, Item, Guard string
	Sequence, Generation                                                             int64
	Revision, Bytes                                                                  int
	Remote, Own                                                                      Scope
	Missing, Conflicts                                                               []string
}
type Receipt struct {
	Token, Source, Digest string
	Rows                  []Snapshot
	Size                  int
}
type incoming struct {
	Receipt
	path, dir, state string
	next             state
}
type Update struct {
	Token, ID, Before, Tip, Branch, Tree, Guard string
	Count                                       int
}

func (c *Core) Inbox() []Snapshot {
	c.mu.Lock()
	defer c.mu.Unlock()
	return slices.Clone(c.state.Inbox)
}
func (c *Core) discard() {
	if c.incoming != nil {
		os.RemoveAll(c.incoming.dir)
		c.incoming = nil
		c.viewer = viewerCache{}
	}
	c.update = nil
}
func (c *Core) CancelImport() { c.mu.Lock(); defer c.mu.Unlock(); c.discard() }
func space(path string, n int) error {
	var free uint64
	if windows.GetDiskFreeSpaceEx(utf16(path), &free, nil, nil) != nil || free < uint64(n)+(16<<20) {
		return errors.New("磁盘空间不足或无法查询可用空间")
	}
	return nil
}
func (c *Core) snapshotRepo(ctx context.Context, p Project, b, tip string) repository {
	if p.Disabled || !slices.Contains(p.Card.Rule.Branches, b) {
		return ""
	}
	rows := c.state.Inbox
	if c.incoming != nil {
		rows = append(slices.Clone(c.incoming.Rows), rows...)
	}
	for _, s := range rows {
		if s.Project == p.Card.ID && s.Branch == b && s.Revision == p.Card.Rule.Revision && s.Dir != "" {
			q := repository(s.Dir)
			if _, e := q.endpoints(ctx, tip, s.Tip); e == nil {
				return q
			}
		}
	}
	return ""
}
func (c *Core) observe(ctx context.Context, p Project, b string) (string, string, error) {
	path := p.Binding.Path
	if path == "" {
		return "", "", errors.New("请先绑定项目目录")
	}
	if p.Binding.Empty {
		id, e := directoryID(path)
		ls, err := os.ReadDir(path)
		if e == nil && err == nil && id == p.Binding.Identity && p.Prepared != "" && len(ls) == 1 && ls[0].Name() == ".git" && unborn(ctx, path, b, p.Prepared) {
			return "", stamp(p), nil
		}
		if e != nil || err != nil || id != p.Binding.Identity || len(ls) != 0 {
			return "", "", errors.New("首次检出目录已变化或非空")
		}
		return "", stamp(p.Binding), nil
	}
	r, e := c.repository(ctx, p)
	if e != nil {
		return "", "", e
	}
	branch, head, e := r.head(ctx)
	if e != nil {
		return "", "", e
	}
	idx, e := indexDigest(path)
	if e != nil {
		return "", "", e
	}
	status, e := r.run(ctx, "status", "--porcelain", "-z", "--untracked-files=all", "--ignored")
	if e != nil {
		return "", "", e
	}
	local, _ := r.branchTip(ctx, p, b)
	return local, stamp([]string{p.Binding.Identity, branch, head, idx, status, local}), nil
}
func (c *Core) InspectImport(ctx context.Context, path string) (out Receipt, err error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.discard()
	if c.state.Updating != nil {
		return out, errors.New("上一次工作区更新仍需核实，请先检查更新")
	}
	raw, e := limited(path)
	if e != nil {
		return out, e
	}
	m, e := readWire(raw, c.state.Peer, c.state.Pair, "D")
	if e != nil || c.state.Role != "L" || len(m.Items) == 0 {
		return out, invalid
	}
	if e = space(c.root, 3*len(raw)); e != nil {
		return out, e
	}
	next := c.state
	if e = c.controls(ctx, &next, m, raw); e != nil {
		return out, e
	}
	root, e := os.MkdirTemp(c.root, "incoming-")
	if e != nil {
		return out, e
	}
	defer func() {
		if err != nil {
			os.RemoveAll(root)
		}
	}()
	if e = os.WriteFile(filepath.Join(root, ".gb-owned"), nil, 0600); e != nil {
		return out, e
	}
	out = Receipt{Token: uuid.NewString(), Source: fingerprint(c.state.Peer), Digest: fingerprint(raw), Size: len(raw)}
	z, _ := zip.NewReader(bytes.NewReader(raw), int64(len(raw)))
	for _, it := range m.Items {
		p, _, e := c.project(it.Project)
		if e != nil || p.Disabled || p.Card.Rule.Revision != it.Revision {
			return out, invalid
		}
		for _, h := range it.Heads {
			if !slices.Contains(p.Card.Rule.Branches, h.Branch) {
				return out, invalid
			}
		}
		dir := filepath.Join(root, it.Id)
		if e = os.Mkdir(dir, 0700); e != nil {
			return out, e
		}
		q := repository(dir)
		if _, e = q.run(ctx, "init", "--bare", "--template=", "--object-format=sha1"); e != nil {
			return out, e
		}
		var alt []string
		if !p.Binding.Empty {
			r, e := c.repository(ctx, p)
			if e != nil {
				return out, e
			}
			alt = append(alt, filepath.Join(string(r), ".git", "objects"))
		}
		for _, s := range c.state.Inbox {
			if s.Project == it.Project && s.Dir != "" && !slices.Contains(alt, filepath.Join(s.Dir, "objects")) {
				alt = append(alt, filepath.Join(s.Dir, "objects"))
			}
		}
		if len(alt) > 0 {
			info := filepath.Join(dir, "objects", "info")
			if e = os.MkdirAll(info, 0700); e != nil {
				return out, e
			}
			if e = os.WriteFile(filepath.Join(info, "alternates"), []byte(filepath.ToSlash(strings.Join(alt, "\n"))+"\n"), 0600); e != nil {
				return out, e
			}
		}
		var missing []string
		for _, v := range it.Requires {
			if _, e = q.run(ctx, "cat-file", "-e", v+"^{commit}"); e != nil {
				missing = append(missing, v)
			}
		}
		if len(missing) == 0 {
			f, e := z.Open(it.name())
			if e != nil {
				return out, e
			}
			data, e := io.ReadAll(f)
			f.Close()
			if e != nil {
				return out, e
			}
			_, pack, _ := bytes.Cut(data, []byte("\n\n"))
			if _, e = q.pipe(ctx, bytes.NewReader(pack), "index-pack", "--strict", "--fix-thin", "--stdin", "--max-input-size=268435456"); e != nil {
				return out, e
			}
			args := []string{"rev-list", "--objects", "--no-object-names"}
			for _, h := range it.Heads {
				args = append(args, h.Tip)
			}
			for _, v := range it.Requires {
				args = append(args, "^"+v)
			}
			list, e := q.run(ctx, args...)
			if e != nil {
				return out, e
			}
			check := filepath.Join(root, "verify")
			if e = os.Mkdir(check, 0700); e != nil {
				return out, e
			}
			if e = verifyObjects(ctx, q, check, data, strings.Fields(list)); e != nil {
				return out, e
			}
			os.RemoveAll(check)
		}
		for _, h := range it.Heads {
			s := Snapshot{ID: uuid.NewString(), Package: m.Package, Project: it.Project, Name: p.Name, Branch: h.Branch, Tip: h.Tip, Sequence: m.Sequence, Generation: m.Generation, Revision: it.Revision, Bytes: it.Size, Item: it.Id, Missing: missing}
			s.Local, s.Guard, e = c.observe(ctx, p, h.Branch)
			if e != nil {
				return out, e
			}
			switch {
			case len(missing) > 0:
				s.Status = "缺基准"
			default:
				s.Dir = dir
				if _, e = q.run(ctx, "update-ref", "refs/heads/"+h.Branch, h.Tip); e != nil {
					return out, e
				}
				base := "empty"
				if h.Expected != nil {
					base = *h.Expected
				}
				s.Remote, e = q.scope(ctx, it.Project, h.Branch, base, h.Tip)
				if e != nil {
					return out, e
				}
				if e = s.classify(ctx, q, p); e != nil {
					return out, e
				}
			}
			for _, old := range c.state.Inbox {
				if old.Project != s.Project || old.Branch != s.Branch {
					continue
				}
				if old.Generation > s.Generation || old.Generation == s.Generation && old.Sequence > s.Sequence && old.Dir != "" {
					s.Result = "乱序 · 已跳过"
				}
				if old.Package == s.Package && (old.Dir != "" || s.Dir == "") {
					s.Result = "重复 · 已跳过"
				}
				if old.Generation == s.Generation && old.Sequence == s.Sequence && old.Package != s.Package {
					return out, invalid
				}
			}
			out.Rows = append(out.Rows, s)
		}
	}
	c.incoming = &incoming{out, path, root, stamp(c.state), next}
	return out, nil
}
func (s *Snapshot) classify(ctx context.Context, q repository, p Project) error {
	if s.Local == "" {
		s.Status = "非当前分支"
		if p.Binding.Empty && s.Branch == p.Card.Rule.Branches[0] {
			s.Status = "首次检出"
		}
		return nil
	}
	base, e := q.line(ctx, "merge-base", s.Local, s.Tip)
	if e != nil {
		s.Status = "无共同历史"
		return nil
	}
	if base != s.Local {
		s.Own, e = q.scope(ctx, s.Project, s.Branch, base, s.Local)
		if e != nil {
			return e
		}
	}
	switch base {
	case s.Tip:
		s.Status = "已包含"
	case s.Local:
		s.Status = "可快进"
	default:
		s.Status = "分叉"
		// merge-tree writes only temporary objects in the quarantine.
		data, err := q.run(ctx, "-c", "merge.conflictStyle=merge", "merge-tree", "--write-tree", "--name-only", "-z", s.Local, s.Tip)
		if err != nil {
			fields := nullFields(data)
			if len(fields) < 2 || !oidRule.MatchString(fields[0]) {
				return err
			}
			for _, f := range fields[1:] {
				if f == "" {
					break
				}
				s.Conflicts = append(s.Conflicts, f)
				if s.Snippets == nil {
					s.Snippets = map[string]string{}
				}
				if len(s.Snippets) < 32 {
					left, e := q.viewerTree(ctx, s.Local, f)
					if e != nil {
						return e
					}
					right, e := q.viewerTree(ctx, s.Tip, f)
					if e != nil {
						return e
					}
					kind := "双方修改"
					if left[f].ID == "" || right[f].ID == "" {
						kind = "删除 / 修改"
					}
					page, e := q.compare(ctx, left[f], right[f])
					if e != nil {
						return e
					}
					text := kind + " " + page.Note
					for _, row := range page.Rows {
						if row.Changed {
							text += "\n本地 " + row.Before + "\n对端 " + row.After
							if len(text) > 600 {
								break
							}
						}
					}
					s.Snippets[f] = string([]rune(text)[:min(800, len([]rune(text)))])
				}
			}
		}
	}
	return nil
}
func (c *Core) AcceptImport(ctx context.Context, token string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	a := c.incoming
	if a == nil || a.Token != token {
		return invalid
	}
	defer c.discard()
	raw, e := limited(a.path)
	if e != nil || fingerprint(raw) != a.Digest || stamp(c.state) != a.state {
		return errors.New("文件或授权状态已变化，请重新预览")
	}
	if e = space(c.root, 2*a.Size); e != nil {
		return e
	}
	n := a.next
	n.Inbox = slices.Clone(n.Inbox)
	saved := map[string]string{}
	for _, s := range a.Rows {
		if s.Result != "" {
			continue
		}
		p, _, e := c.project(s.Project)
		if e != nil {
			return e
		}
		_, g, e := c.observe(ctx, p, s.Branch)
		if e != nil || g != s.Guard {
			return errors.New("本地仓库已变化，请重新预览")
		}
		if s.Dir != "" && saved[s.Dir] == "" {
			q := repository(s.Dir)
			if _, e = q.run(ctx, "repack", "-ad"); e != nil {
				return e
			}
			alt := filepath.Join(s.Dir, "objects", "info", "alternates")
			if e = os.Remove(alt); e != nil && !os.IsNotExist(e) {
				return e
			}
			if _, e = q.run(ctx, "fsck", "--full", "--no-dangling"); e != nil {
				return e
			}
			if e = os.WriteFile(filepath.Join(s.Dir, ".gb-owned"), nil, 0600); e != nil {
				return e
			}
			saved[s.Dir] = filepath.Join(c.root, "snapshot-"+uuid.NewString())
		}
	}
	committed := false
	defer func() {
		if !committed {
			for _, dest := range saved {
				os.RemoveAll(dest)
			}
		}
	}()
	for src, dest := range saved {
		if e = os.Rename(src, dest); e != nil {
			return e
		}
	}
	count := 0
	for _, s := range a.Rows {
		if s.Result != "" {
			continue
		}
		count++
		msg := Message{Kind: "received", Project: s.Project, Branch: s.Branch, Package: s.Package, Item: s.Item, Oids: []string{s.Tip}, Epoch: s.Generation, Version: 1}
		if s.Dir == "" {
			msg.Kind = "missing"
			msg.Oids = s.Missing[:min(16, len(s.Missing))]
			s.Result = "待补包"
		} else {
			s.Dir = saved[s.Dir]
			s.Result = "快照已保存"
			if s.Status == "已包含" {
				s.Result = "已包含"
			}
		}
		n.Exchange.Queue = slices.DeleteFunc(n.Exchange.Queue, func(m Message) bool {
			return m.Project == s.Project && m.Branch == s.Branch && m.Kind == "missing" && (s.Dir != "" || m.Package == s.Package)
		})
		n.Exchange.Queue = append(n.Exchange.Queue, msg)
		for i, v := range n.Inbox {
			if v.Project == s.Project && v.Branch == s.Branch && s.Dir != "" && (v.Result == "快照已保存" || v.Result == "待补包") {
				n.Inbox[i].Result = "已由新快照替代"
			}
		}
		n.Inbox = append(n.Inbox, s)
	}
	if count == 0 {
		return nil
	}
	e = c.save(n, "接收交接包", "", fmt.Sprintf("%s · %d B · %d 分支", a.Rows[0].Package, a.Size, count))
	committed = e == nil
	return e
}
