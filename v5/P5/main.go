package main

import (
	"context"
	"embed"
	"errors"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"sync"
	"time"

	"gitbridge/p5/internal/core"
	"github.com/google/uuid"
	"github.com/wailsapp/wails/v2"
	"github.com/wailsapp/wails/v2/pkg/options"
	"github.com/wailsapp/wails/v2/pkg/options/assetserver"
	"github.com/wailsapp/wails/v2/pkg/options/windows"
	"github.com/wailsapp/wails/v2/pkg/runtime"
	win "golang.org/x/sys/windows"
)

//go:embed all:dist
var assets embed.FS

type Selection struct{ Token, Name string }
type selection struct {
	path, kind string
	expires    time.Time
}
type Bridge struct {
	service    *core.Core
	failure    error
	ctx        context.Context
	mu         sync.Mutex
	selections map[string]selection
	reads      map[string]context.CancelFunc
}

func (b *Bridge) choose(name, kind, extension string, save, dir bool) (Selection, error) {
	if b.failure != nil {
		return Selection{}, b.failure
	}
	var path string
	var err error
	switch {
	case dir:
		path, err = runtime.OpenDirectoryDialog(b.ctx, runtime.OpenDialogOptions{Title: name, CanCreateDirectories: true})
	case save:
		path, err = runtime.SaveFileDialog(b.ctx, runtime.SaveDialogOptions{Title: name, DefaultFilename: "GitBridge-" + uuid.NewString() + extension, Filters: []runtime.FileFilter{{DisplayName: name, Pattern: "*" + extension}}})
	default:
		path, err = runtime.OpenFileDialog(b.ctx, runtime.OpenDialogOptions{Title: name, Filters: []runtime.FileFilter{{DisplayName: name, Pattern: "*" + extension}}})
	}
	if err != nil {
		return Selection{}, errors.New("无法打开系统文件选择窗口")
	}
	if path == "" {
		return Selection{}, nil
	}
	if save && filepath.Ext(path) == "" {
		path += extension
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	for key, item := range b.selections {
		if time.Now().After(item.expires) {
			delete(b.selections, key)
		}
	}
	if len(b.selections) >= 48 {
		return Selection{}, errors.New("文件选择次数超过上限，请关闭对话框后重新打开应用")
	}
	token := uuid.NewString()
	b.selections[token] = selection{path, kind, time.Now().Add(10 * time.Minute)}
	return Selection{token, path}, nil
}

func (b *Bridge) Choose(kind string) (Selection, error) {
	switch kind {
	case "directory":
		return b.choose("选择本地仓库或工作目录", kind, "", false, true)
	case "card":
		return b.choose("选择 GBPair1 配对或授权文件", kind, ".gbpair", false, false)
	case "saveCard":
		return b.choose("保存 GBPair1 文件", kind, ".gbpair", true, false)
	case "import":
		return b.choose("选择服务端交接包", kind, ".gbx", false, false)
	case "control":
		return b.choose("选择纯控制包", kind, ".gbx", false, false)
	case "basis":
		return b.choose("选择绑定历史凭据", kind, ".gbbase", false, false)
	case "saveBasis":
		return b.choose("保存绑定历史凭据", kind, ".gbbase", true, false)
	default:
		return Selection{}, errors.New("选择用途无效")
	}
}

func (b *Bridge) path(token, kind string) (string, error) {
	if b.failure != nil {
		return "", b.failure
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	item, ok := b.selections[token]
	if !ok || item.kind != kind || time.Now().After(item.expires) {
		return "", errors.New("文件或目录选择已失效，请重新选择")
	}
	return item.path, nil
}

func (b *Bridge) Initialize(role string) error {
	if b.failure != nil {
		return b.failure
	}
	return b.service.Initialize(role)
}
func (b *Bridge) Device() (core.Device, error) {
	if b.failure != nil {
		return core.Device{}, b.failure
	}
	return b.service.Device()
}
func (b *Bridge) InspectCard(token string) (core.CardView, error) {
	path, err := b.path(token, "card")
	if err != nil {
		return core.CardView{}, err
	}
	return b.service.InspectCard(path)
}
func (b *Bridge) ImportCard(token, verified, kind string) error {
	path, err := b.path(token, "card")
	if err != nil {
		return err
	}
	return b.service.ImportCard(path, verified, kind)
}
func (b *Bridge) ExportCard(token, kind string) error {
	path, err := b.path(token, "saveCard")
	if err != nil {
		return err
	}
	return b.service.ExportCard(path, kind)
}
func (b *Bridge) ExportBasis(id, token string) error {
	path, err := b.path(token, "saveBasis")
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	return b.service.ExportBasis(ctx, id, path)
}
func (b *Bridge) ImportBasis(id, token string) error {
	path, err := b.path(token, "basis")
	if err != nil {
		return err
	}
	return b.service.ImportBasis(id, path)
}
func (b *Bridge) AddProject(name, token string, branches []string, routes []core.Route) error {
	path, err := b.path(token, "directory")
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	return b.service.AddProject(ctx, name, path, branches, routes)
}
func (b *Bridge) Rename(id, name string) error {
	if b.failure != nil {
		return b.failure
	}
	return b.service.Rename(id, name)
}
func (b *Bridge) SetProjectActive(id string, active bool) error {
	if b.failure != nil {
		return b.failure
	}
	return b.service.SetProjectActive(id, active)
}
func (b *Bridge) PrepareBind(id, token string) (core.BindPlan, error) {
	path, err := b.path(token, "directory")
	if err != nil {
		return core.BindPlan{}, err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	return b.service.PrepareBind(ctx, id, path)
}
func (b *Bridge) ConfirmBind(token string) error {
	if b.failure != nil {
		return b.failure
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	return b.service.ConfirmBind(ctx, token)
}
func (b *Bridge) PrepareCheckout(id, branch string) (core.Checkout, error) {
	if b.failure != nil {
		return core.Checkout{}, b.failure
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	return b.service.PrepareCheckout(ctx, id, branch)
}
func (b *Bridge) ConfirmCheckout(token string) error {
	if b.failure != nil {
		return b.failure
	}
	return b.service.ConfirmCheckout(token)
}
func (b *Bridge) ReconcileCheckout() error {
	if b.failure != nil {
		return b.failure
	}
	return b.service.ReconcileCheckout()
}
func (b *Bridge) DiscardPlans() {
	if b.service != nil {
		b.service.DiscardPlans()
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	clear(b.selections)
}

func (b *Bridge) beginRead(id string) (context.Context, func(), error) {
	if b.failure != nil {
		return nil, nil, b.failure
	}
	if _, err := uuid.Parse(id); err != nil || len(id) != 36 {
		return nil, nil, errors.New("读取标识无效")
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.reads[id] != nil || len(b.reads) >= 16 {
		return nil, nil, errors.New("读取请求繁忙，请重试")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	b.reads[id] = cancel
	return ctx, func() { cancel(); b.mu.Lock(); delete(b.reads, id); b.mu.Unlock() }, nil
}
func (b *Bridge) CancelRead(id string) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if cancel := b.reads[id]; cancel != nil {
		cancel()
	}
}
func (b *Bridge) RepoStatus(request, id string) (core.RepoStatus, error) {
	ctx, finish, err := b.beginRead(request)
	if err != nil {
		return core.RepoStatus{}, err
	}
	defer finish()
	return b.service.RepoStatus(ctx, id)
}
func (b *Bridge) Commits(request, id, branch, query, tip string, offset int) (core.CommitPage, error) {
	ctx, finish, err := b.beginRead(request)
	if err != nil {
		return core.CommitPage{}, err
	}
	defer finish()
	return b.service.Commits(ctx, id, branch, query, tip, offset)
}
func (b *Bridge) Detail(request, id, branch, commit string) (core.Detail, error) {
	ctx, finish, err := b.beginRead(request)
	if err != nil {
		return core.Detail{}, err
	}
	defer finish()
	return b.service.Detail(ctx, id, branch, commit)
}

func main() {
	profile := flag.String("profile", "default", "V5 local profile")
	flag.Parse()
	root := os.Getenv("LOCALAPPDATA")
	var service *core.Core
	var failure error
	if !regexp.MustCompile("^[a-zA-Z0-9_-]{1,36}$").MatchString(*profile) || root == "" {
		failure = errors.New("无效的 V5 配置名或本机数据路径")
	} else {
		root = filepath.Join(root, "GitBridge", "V5", "P5", "profiles", *profile)
		service, failure = core.Open(root)
	}
	if failure != nil {
		message, _ := win.UTF16PtrFromString(failure.Error())
		caption, _ := win.UTF16PtrFromString("GitBridge V5 · P5 · 设备未就绪")
		// A denied instance never initializes WebView or creates a browser profile.
		_, _ = win.MessageBox(0, message, caption, win.MB_OK|win.MB_ICONERROR)
		return
	}
	defer service.Close()
	webview := filepath.Join(root, "webview")
	bridge := &Bridge{service: service, selections: map[string]selection{}, reads: map[string]context.CancelFunc{}}
	if err := wails.Run(&options.App{
		Title: "GitBridge V5 · P5", Width: 1440, Height: 900, MinWidth: 800, MinHeight: 490,
		AssetServer: &assetserver.Options{Assets: assets}, Bind: []interface{}{bridge},
		OnStartup:   func(ctx context.Context) { bridge.ctx = ctx },
		DragAndDrop: &options.DragAndDrop{DisableWebViewDrop: true},
		Windows:     &windows.Options{DisablePinchZoom: true, WebviewUserDataPath: webview},
	}); err != nil {
		fmt.Fprintln(os.Stderr, "GitBridge desktop startup failed")
	}
}
func (b *Bridge) Scope(request, id, branch, base, tip, other string) (core.Scope, error) {
	ctx, done, e := b.beginRead(request)
	if e != nil {
		return core.Scope{}, e
	}
	defer done()
	return b.service.Combined(ctx, id, branch, base, tip, other)
}
func (b *Bridge) Lines(request, id, branch, base, tip, path string, offset int) (core.Page, error) {
	ctx, done, e := b.beginRead(request)
	if e != nil {
		return core.Page{}, e
	}
	defer done()
	return b.service.Lines(ctx, id, branch, base, tip, path, offset)
}

func (b *Bridge) Preview(id string, branches []string) (core.Batch, error) {
	return b.service.Preview(b.ctx, id, branches)
}
func (b *Bridge) Publish(digest string, budget int, full, over bool) (core.Batch, error) {
	return b.service.Publish(b.ctx, digest, budget, full, over)
}
func (b *Bridge) Outbox() []core.Batch                          { return b.service.Outbox() }
func (b *Bridge) Retrieve(id string, mark bool) (string, error) { return b.service.Retrieve(id, mark) }
func (b *Bridge) CancelExport()                                 { b.service.CancelExport() }
func (b *Bridge) Advertise(id, branch string) error             { return b.service.Advertise(b.ctx, id, branch) }
func (b *Bridge) Control(token string) error {
	path, e := b.path(token, "control")
	if e != nil {
		return e
	}
	return b.service.Control(b.ctx, path)
}

func (b *Bridge) InspectImport(token string) (core.Receipt, error) {
	path, e := b.path(token, "import")
	if e != nil {
		return core.Receipt{}, e
	}
	return b.service.InspectImport(b.ctx, path)
}
func (b *Bridge) CancelImport()                              { b.service.CancelImport() }
func (b *Bridge) AcceptImport(token string) error            { return b.service.AcceptImport(b.ctx, token) }
func (b *Bridge) Inbox() []core.Snapshot                     { return b.service.Inbox() }
func (b *Bridge) CheckUpdate(id string) (core.Update, error) { return b.service.CheckUpdate(b.ctx, id) }
func (b *Bridge) ApplyUpdate(token string) error             { return b.service.ApplyUpdate(token) }
