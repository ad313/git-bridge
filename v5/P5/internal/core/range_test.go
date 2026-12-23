package core

import (
	"context"
	"os"
	"path/filepath"
	"testing"
)

func TestImportRange(t *testing.T) {
	ctx := context.Background()
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "D"), "D")
	w := filepath.Join(root, "work")
	ok(t, os.Mkdir(w, 0700))
	g := func(args ...string) string { return git(t, w, args...) }
	g("init", "-q", "--template=", "-b", "develop", "--object-format=sha1")
	g("config", "user.name", "Viewer")
	g("config", "user.email", "viewer@example.invalid")
	g("config", "core.autocrlf", "false")
	for _, dir := range []string{"src", "tests"} {
		ok(t, os.Mkdir(filepath.Join(w, dir), 0700))
	}
	put := func(path, data string) { makeFile(t, w, path, data) }
	remove := func(path string) { ok(t, os.Remove(filepath.Join(w, path))) }
	commit := func(name string) string { g("add", "-A"); g("commit", "-qm", name); return g("rev-parse", "HEAD") }
	put("src/price.ts", "v1")
	put("old.txt", "x")
	put("back.txt", "1")
	a := commit("A")
	put("src/price.ts", "v2")
	put("tests/price.ts", "a")
	put("old.txt", "y")
	put("back.txt", "2")
	b := commit("B")
	put("src/price.ts", "v3")
	put("tests/price.ts", "b")
	remove("old.txt")
	put("back.txt", "1")
	put("temp.txt", "t")
	c := commit("C")
	put("src/price.ts", "v4")
	remove("temp.txt")
	put("empty.txt", "")
	tip := commit("D")

	bare := filepath.Join(root, "demo.git")
	git(t, root, "clone", "--bare", "-q", w, bare)
	ok(t, d.AddProject(ctx, "Demo", bare, []string{"develop"}, nil))
	l := pairP4(t, root, d)
	id := d.state.Projects[0].Card.ID
	proof := filepath.Join(root, "proof.gbbase")
	ok(t, d.ExportBasis(ctx, id, proof))
	ok(t, l.ImportBasis(id, proof))
	local := filepath.Join(root, "worktree")
	git(t, root, "clone", "-q", bare, local)
	git(t, local, "switch", "-qC", "develop", a)
	git(t, local, "config", "user.name", "Test")
	git(t, local, "config", "user.email", "test@example.invalid")
	makeFile(t, local, "mine.txt", "local only")
	git(t, local, "add", ".")
	git(t, local, "commit", "-qm", "local")
	bind := take(l.PrepareBind(ctx, id, local))(t)
	ok(t, l.ConfirmBind(ctx, bind.Token))
	k := keyOf(id, "develop")
	publish := func() Batch {
		trial := take(d.Preview(ctx, id, []string{"develop"}))(t)
		return take(d.Publish(ctx, trial.Digest, limit, true, true))(t)
	}
	git(t, bare, "update-ref", "refs/heads/develop", a)
	old := publish()
	git(t, bare, "update-ref", "refs/heads/develop", tip)
	d.state.Exchange.Known = map[string]Hold{k: {0, []string{a}}}
	pack := publish()
	v := take(l.InspectImport(ctx, pack.Path))(t)
	row := v.Rows[0]
	equal(t, row.Status, "分叉")
	if len(row.Own.Files) != 1 || row.Own.Files[0].Path != "mine.txt" {
		t.Fatal(row.Own)
	}
	verify := func(label string) {
		sc := take(l.Scope(ctx, id, "develop", a, tip))(t)
		if len(sc.Files) != 6 || len(sc.Commits) != 3 || sc.Changes != 12 || sc.Net != 4 {
			t.Fatal(sc)
		}
		for _, f := range sc.Files {
			if f.Count != map[string]int{"src/price.ts": 3, "tests/price.ts": 2, "old.txt": 2, "back.txt": 2, "temp.txt": 2, "empty.txt": 1}[f.Path] {
				t.Fatal(f)
			}
		}
		one := take(l.Scope(ctx, id, "develop", "single", c))(t)
		equal(t, one.Base, b)
		line := take(l.Lines(ctx, id, "develop", "single", c, "src/price.ts", 0))(t)
		equal(t, line.Rows[0].Before, "v2")
		equal(t, line.Rows[0].After, "v3")
		all := take(l.Lines(ctx, id, "develop", a, tip, "src/price.ts", 0))(t)
		equal(t, all.Rows[0].Before, "v1")
		equal(t, all.Rows[0].After, "v4")
		empty := take(l.Lines(ctx, id, "develop", a, tip, "empty.txt", 0))(t)
		if empty.Right.Size != 0 || empty.Right.ID == "" {
			t.Fatal(empty)
		}
		t.Log(label, "A → D", a, tip, "3 commits / 12 changes / 6 paths / 4 net / empty OK / mine.txt excluded")
		t.Log("B → C", b, c, "v2 → v3, return v1 → v4")
	}
	verify("导入预览")
	ok(t, l.AcceptImport(ctx, v.Token))
	verify("导入详情")
	send := func() {
		trial := take(l.Preview(ctx, id, nil))(t)
		batch := take(l.Publish(ctx, trial.Digest, limit, true, true))(t)
		ok(t, d.Control(ctx, batch.Path))
	}
	send()
	equal(t, d.state.Exchange.Known[k].Oids[0], tip)
	l.state.Exchange.Queue = []Message{{Kind: "received", Project: id, Branch: "develop", Package: old.Manifest.Package, Item: old.Manifest.Items[0].Id, Epoch: 1, Version: 1, Oids: []string{a}}}
	send()
	equal(t, d.state.Exchange.Known[k].Oids[0], tip)
	t.Log("新控制包携带旧批次回执，基线保持 D")
}
