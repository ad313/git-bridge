package core

import (
	"archive/zip"
	"bytes"
	"context"
	"encoding/json"
	"github.com/google/uuid"
	"io"
	"os"
	"path/filepath"
	"testing"
)

func TestIndependent(t *testing.T) {
	root := t.TempDir()
	ctx := context.Background()
	d := newDevice(t, filepath.Join(root, "D"), "D")
	w, b := fixture(t, root, "One")
	_, other := fixture(t, root, "Two")
	for i, bare := range []string{b, other} {
		ok(t, d.AddProject(ctx, []string{"One", "Two"}[i], bare, []string{"develop"}, nil))
	}
	l := pairP4(t, root, d)
	for _, p := range l.state.Projects {
		dir := filepath.Join(root, p.Name)
		ok(t, os.Mkdir(dir, 0700))
		plan := take(l.PrepareBind(ctx, p.Card.ID, dir))(t)
		ok(t, l.ConfirmBind(ctx, plan.Token))
	}
	id := d.state.Projects[0].Card.ID
	base := git(t, b, "rev-parse", "develop")
	d.state.Exchange.Known = map[string]Hold{keyOf(id, "develop"): {1, []string{base}}}
	makeFile(t, w, "added", "delta")
	git(t, w, "add", ".")
	git(t, w, "commit", "-qm", "delta")
	git(t, w, "push", "-q", b, "develop")
	var m Manifest
	payload := map[string][]byte{}
	for i, p := range d.state.Projects {
		batch := take(d.Preview(ctx, p.Card.ID, []string{"develop"}))(t)
		if i == 0 {
			m = batch.Manifest
		} else {
			m.Items = append(m.Items, batch.Manifest.Items...)
		}
		name := batch.Manifest.Items[0].name()
		raw := d.draft.raw
		z := take(zip.NewReader(bytes.NewReader(raw), int64(len(raw))))(t)
		f := take(z.Open(name))(t)
		payload[name] = take(io.ReadAll(f))(t)
		f.Close()
	}
	file := filepath.Join(root, "mixed.gbx")
	write := func(extra string) {
		data := take(json.Marshal(m))(t)
		sig := take(d.identity.signMode(data, 2))(t)
		var buf bytes.Buffer
		z := zip.NewWriter(&buf)
		add := func(k string, v []byte) { _, e := take(z.Create(k))(t).Write(v); ok(t, e) }
		add("manifest.json", data)
		add("manifest.sig", sig)
		for k, v := range payload {
			add(k, v)
		}
		if extra != "" {
			add(extra, data)
		}
		ok(t, z.Close())
		ok(t, os.WriteFile(file, buf.Bytes(), 0600))
	}
	before := stamp(l.state)
	refuse := func(reason string) {
		if _, e := l.InspectImport(ctx, file); e == nil {
			t.Fatal(reason)
		}
		equal(t, before, stamp(l.state))
		t.Log("整包拒绝", reason)
	}
	for _, k := range []string{"../escape", "manifest.json"} {
		write(k)
		refuse(k)
	}
	m.Items[1].Revision++
	write("")
	refuse("过期授权")
	m.Items[1].Revision--
	pair := m.Pair
	m.Pair = uuid.NewString()
	write("")
	refuse("其他配对")
	m.Pair = pair
	if space(root, 1<<60) == nil {
		t.Fatal("space")
	}
	t.Log("可用空间检查拒绝超出容量的预算")
	write("")
	a := take(l.InspectImport(ctx, file))(t)
	equal(t, a.Rows[0].Missing[0], base)
	equal(t, a.Rows[1].Status, "首次检出")
	ok(t, l.AcceptImport(ctx, a.Token))
	q := l.state.Exchange.Queue
	if len(q) != 2 || q[0].Kind != "missing" || q[1].Kind != "received" {
		t.Fatal(q)
	}
	if len(q[0].Oids) != 1 || q[0].Oids[0] != base {
		t.Fatal("request")
	}
	t.Log("第一项目缺基准", base, "第二项目已固定", a.Rows[1].Tip, "包字节", a.Size)
	plan := take(l.CheckUpdate(ctx, a.Rows[1].ID))(t)
	n := l.state
	n.Updating = &plan
	ok(t, l.save(n, "模拟写前退出", "", ""))
	l.Close()
	reopened := take(Open(l.root))(t)
	defer reopened.Close()
	if reopened.state.Updating != nil || len(reopened.Inbox()) != 2 {
		t.Fatal("journal")
	}
	second := take(reopened.CheckUpdate(ctx, plan.ID))(t)
	n = reopened.state
	n.Updating = &second
	ok(t, reopened.save(n, "模拟初始化后退出", "", ""))
	git(t, filepath.Join(root, "Two"), "init", "-q", "--template=", "-b", "develop")
	reopened.Close()
	reopened = take(Open(l.root))(t)
	defer reopened.Close()
	if reopened.state.Updating != nil || reopened.state.Projects[1].Prepared == "" {
		t.Fatal("unborn recovery")
	}
	t.Log("初始化后重开，空仓库身份已复核，等待用户重新确认")
	ok(t, reopened.ApplyUpdate(take(reopened.CheckUpdate(ctx, plan.ID))(t).Token))
	equal(t, git(t, filepath.Join(root, "Two"), "rev-parse", "HEAD"), plan.Tip)
	t.Log("写前中断重开，第二项目首次检出", plan.Tip)
	d.state.Exchange.Known = nil
	d.state.Exchange.Sequence = m.Sequence
	full := take(d.Preview(ctx, id, []string{"develop"}))(t)
	batch := take(d.Publish(ctx, full.Digest, limit, true, true))(t)
	a = take(reopened.InspectImport(ctx, batch.Path))(t)
	ok(t, reopened.AcceptImport(ctx, a.Token))
	equal(t, reopened.Inbox()[0].Result, "已由新快照替代")
	for _, msg := range reopened.state.Exchange.Queue {
		if msg.Kind == "missing" {
			t.Fatal("obsolete missing")
		}
	}
	t.Log("全量补包成功", a.Rows[0].Tip)
}
