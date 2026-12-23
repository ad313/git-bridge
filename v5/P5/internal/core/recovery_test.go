package core

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
)

func TestP5Crash(t *testing.T) {
	ctx := context.Background()
	if phase := os.Getenv("P5_CHILD"); phase != "" {
		root := os.Getenv("P5_LAB")
		if filepath.Dir(filepath.Dir(filepath.Dir(root))) != filepath.Clean(os.TempDir()) || filepath.Base(root) != "peer" || filepath.Base(filepath.Dir(root)) != "001" {
			t.Fatal("unexpected lab")
		}
		l := take(Open(root))(t)
		v := take(l.InspectImport(ctx, os.Getenv("P5_INPUT")))(t)
		if phase == "inspect" {
			os.Exit(51)
		}
		ok(t, l.AcceptImport(ctx, v.Token))
		os.Exit(52)
	}
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "sender"), "D")
	_, bare := fixture(t, root, "Crash")
	ok(t, d.AddProject(ctx, "Crash", bare, []string{"develop"}, nil))
	l := pairP4(t, root, d)
	id := l.state.Projects[0].Card.ID
	work := filepath.Join(root, "target")
	ok(t, os.Mkdir(work, 0700))
	plan := take(l.PrepareBind(ctx, id, work))(t)
	ok(t, l.ConfirmBind(ctx, plan.Token))
	b := take(d.Preview(ctx, id, []string{"develop"}))(t)
	batch := take(d.Publish(ctx, b.Digest, limit, true, true))(t)
	v := take(l.InspectImport(ctx, batch.Path))(t)
	before := stamp(l.state)
	_, e := l.db.Exec("CREATE TEMP TRIGGER block_write BEFORE UPDATE ON device BEGIN SELECT RAISE(ABORT,'test capacity'); END")
	ok(t, e)
	if l.AcceptImport(ctx, v.Token) == nil {
		t.Fatal("write unexpectedly succeeded")
	}
	equal(t, stamp(l.state), before)
	if len(take(filepath.Glob(filepath.Join(l.root, "snapshot-*")))(t)) != 0 {
		t.Fatal("orphan")
	}
	t.Log("注入 SQLite 写入失败，进度与回执保持原值，快照目录无残留")
	l.Close()
	for i, phase := range []string{"inspect", "accept"} {
		cmd := exec.Command(os.Args[0], "-test.run=^TestP5Crash$")
		cmd.Env = append(os.Environ(), "P5_CHILD="+phase, "P5_LAB="+l.root, "P5_INPUT="+batch.Path)
		data, e := cmd.CombinedOutput()
		if e == nil || cmd.ProcessState.ExitCode() != 51+i {
			t.Fatal(e, string(data))
		}
		n := take(Open(l.root))(t)
		if len(n.Inbox()) != i || len(n.state.Exchange.Queue) != i || len(take(filepath.Glob(filepath.Join(l.root, "incoming-*")))(t)) != 0 || len(take(os.ReadDir(work))(t)) != 0 {
			n.Close()
			t.Fatal("state mismatch")
		}
		if i == 1 {
			u := take(n.CheckUpdate(ctx, n.Inbox()[0].ID))(t)
			equal(t, u.Tip, b.Ranges[0].Tip)
		}
		n.Close()
		t.Log(phase, "exit", 51+i, "snapshots and receipts", i, "工作目录仍空")
	}
}
