package core

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestP5(t *testing.T) {
	ctx := context.Background()
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "server"), "D")
	w, b := fixture(t, root, "Finance")
	ok(t, d.AddProject(ctx, "Finance", b, []string{"develop", "review"}, nil))
	id := d.state.Projects[0].Card.ID
	l := pairP4(t, root, d)
	local := filepath.Join(root, "client")
	ok(t, os.Mkdir(local, 0700))
	plan := take(l.PrepareBind(ctx, id, local))(t)
	ok(t, l.ConfirmBind(ctx, plan.Token))
	publish := func(c *Core, bs ...string) Batch {
		v := take(c.Preview(ctx, id, bs))(t)
		return take(c.Publish(ctx, v.Digest, limit, true, true))(t)
	}
	reject := func(label string, e error) {
		if e == nil {
			t.Fatal(label)
		}
		t.Log("阻止", label, e)
	}
	inspect := func(file string) Receipt { return take(l.InspectImport(ctx, file))(t) }
	accept := func(file string) Snapshot { v := inspect(file); ok(t, l.AcceptImport(ctx, v.Token)); return v.Rows[0] }
	check := func(s Snapshot) Update { return take(l.CheckUpdate(ctx, s.ID))(t) }
	verify := func(tip string) {
		head := git(t, local, "rev-parse", "HEAD")
		tree := git(t, local, "write-tree")
		equal(t, head, tip)
		equal(t, tree, git(t, b, "rev-parse", tip+"^{tree}"))
		equal(t, git(t, local, "status", "--porcelain"), "")
		t.Log("HEAD", head, "tree", tree)
	}
	first := publish(d, "develop")
	if os.Getenv("P5_UI") == "1" {
		captureBrowser(t, d, l, id, "", "P5First", first.Path)
		verify(first.Ranges[0].Tip)
	}
	var delayed Batch
	var s Snapshot
	var v Receipt
	var e error
	if os.Getenv("P5_UI") != "1" {
		delayed = publish(d, "develop")
		path := filepath.Join(root, "input.gbx")
		raw := readFile(t, first.Path)
		ok(t, os.WriteFile(path, raw, 0600))
		before := stamp(l.state)
		v = inspect(path)
		dir := l.incoming.dir
		l.CancelImport()
		equal(t, before, stamp(l.state))
		if _, e := os.Stat(dir); !os.IsNotExist(e) {
			t.Fatal("quarantine")
		}
		t.Log("T07 取消预览状态不变，隔离目录已释放")
		v = inspect(path)
		makeFile(t, root, "input.gbx", "damaged")
		reject("替换", l.AcceptImport(ctx, v.Token))
		_, e = l.InspectImport(ctx, path)
		reject("损坏", e)
		_, e = d.InspectImport(ctx, first.Path)
		reject("错设备", e)
		equal(t, before, stamp(l.state))
		s = accept(first.Path)
		equal(t, s.Status, "首次检出")
		if len(take(os.ReadDir(local))(t)) != 0 {
			t.Fatal("snapshot moved HEAD")
		}
		ok(t, l.ApplyUpdate(check(s).Token))
		verify(s.Tip)
		before = stamp(l.state)
		accept(first.Path)
		equal(t, before, stamp(l.state))
		t.Log("重复包无副作用")
		same := publish(d, "develop")
		equal(t, accept(same.Path).Status, "已包含")
	}
	ok(t, d.Control(ctx, publish(l).Path))
	git(t, local, "config", "core.autocrlf", "false")
	git(t, local, "config", "user.name", "Test")
	git(t, local, "config", "user.email", "test@example.invalid")
	for _, name := range []string{"B", "C", "D"} {
		makeFile(t, w, "首页.txt", name+"\n")
		makeFile(t, w, "empty.txt", "")
		makeFile(t, w, "collision.txt", "incoming")
		git(t, w, "add", "-f", ".")
		git(t, w, "commit", "-qm", name)
	}
	git(t, w, "push", "-q", b, "develop")
	delta := publish(d, "develop")
	if delta.Full {
		t.Fatal("expected delta")
	}
	if os.Getenv("P5_UI") == "1" {
		captureBrowser(t, d, l, id, "", "P5", delta.Path)
		verify(delta.Ranges[0].Tip)
		return
	}
	v = inspect(delta.Path)
	makeFile(t, local, "external", "new")
	reject("预览后变化", l.AcceptImport(ctx, v.Token))
	ok(t, os.Remove(filepath.Join(local, "external")))
	u := accept(delta.Path)
	equal(t, u.Status, "可快进")
	t.Log("增量", u.Remote.Base, "→", u.Tip, delta.Size, "B", len(u.Remote.Commits), "commits")
	a := check(u)
	l.CancelImport()
	reject("取消快进", l.ApplyUpdate(a.Token))
	verify(s.Tip)
	blocked := func(label string) { _, e := l.CheckUpdate(ctx, u.ID); reject(label, e) }
	makeFile(t, local, "首页.txt", "dirty")
	git(t, local, "add", ".")
	blocked("脏索引")
	git(t, local, "restore", "--staged", "--worktree", ".")
	makeFile(t, local, "collision.txt", "keep")
	blocked("忽略碰撞")
	equal(t, string(readFile(t, filepath.Join(local, "collision.txt"))), "keep")
	ok(t, os.Remove(filepath.Join(local, "collision.txt")))
	makeFile(t, local, "empty.txt", "keep")
	blocked("未跟踪碰撞")
	ok(t, os.Remove(filepath.Join(local, "empty.txt")))
	git(t, local, "switch", "--detach", "-q")
	blocked("分离 HEAD")
	git(t, local, "switch", "-q", "develop")
	git(t, local, "switch", "-qc", "review")
	blocked("非当前分支")
	git(t, local, "switch", "-q", "develop")
	a = check(u)
	makeFile(t, local, "首页.txt", "external")
	reject("外部变化", l.ApplyUpdate(a.Token))
	git(t, local, "restore", ".")
	ok(t, l.ApplyUpdate(check(u).Token))
	verify(u.Tip)
	old := accept(delayed.Path)
	equal(t, old.Result, "乱序 · 已跳过")
	t.Log("未见旧包被跳过", old.Sequence)
	if old.Result == "" {
		t.Fatal("order")
	}
	verify(u.Tip)
	git(t, local, "commit", "--allow-empty", "-qm", "local")
	ahead := git(t, local, "rev-parse", "HEAD")
	equal(t, accept(publish(d, "develop").Path).Status, "已包含")
	equal(t, git(t, local, "rev-parse", "HEAD"), ahead)
	t.Log("本地领先未后退", ahead)
	makeFile(t, local, "首页.txt", "local")
	makeFile(t, local, "private.txt", "private")
	git(t, local, "add", ".")
	git(t, local, "commit", "-qm", "local edit")
	makeFile(t, w, "首页.txt", "remote")
	git(t, w, "commit", "-qam", "remote")
	git(t, w, "push", "-q", b, "develop")
	fork := accept(publish(d, "develop").Path)
	equal(t, fork.Status, "分叉")
	equal(t, strings.Join(fork.Conflicts, ""), "首页.txt")
	for _, f := range fork.Remote.Files {
		if f.Path == "private.txt" {
			t.Fatal("local leak")
		}
	}
	_, e = l.CheckUpdate(ctx, fork.ID)
	reject("分叉", e)
	t.Log("分叉仅保存快照，冲突", fork.Conflicts, fork.Snippets)
	head := git(t, local, "rev-parse", "HEAD")
	git(t, w, "switch", "--orphan", "unrelated")
	makeFile(t, w, "new.txt", "new")
	git(t, w, "add", ".")
	git(t, w, "commit", "-qm", "other history")
	git(t, w, "push", "-qf", b, "HEAD:develop")
	unrelated := accept(publish(d, "develop").Path)
	equal(t, unrelated.Status, "无共同历史")
	_, e = l.CheckUpdate(ctx, unrelated.ID)
	reject("无共同历史", e)
	equal(t, git(t, local, "rev-parse", "HEAD"), head)
}
