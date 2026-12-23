package core

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestViewer(t *testing.T) {
	ctx := context.Background()
	defer peakMemory(t)()
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "device"), "D")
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
	g("switch", "-qc", "edge")
	put("long.txt", "old\n"+strings.Repeat("unchanged\n", 49998)+"end\n")
	put("Case.txt", "case")
	edge := commit("start")
	g("switch", "-qc", "side")
	put("side", "branch")
	commit("side")
	g("switch", "-q", "edge")
	put("long.txt", "new\n"+strings.Repeat("unchanged\n", 49998)+"last\n")
	put("bad.bin", "a\x00b")
	put("invalid", "\xff")
	put("big", strings.Repeat("a", 4194305))
	put("a&b", "<img src=x onerror=alert(1)>\n")
	g("mv", "src/price.ts", "renamed")
	g("add", "-A")
	g("update-index", "--chmod=+x", "back.txt")
	g("update-index", "--add", "--cacheinfo", "100644,"+g("rev-parse", "HEAD:Case.txt")+",case.txt")
	g("commit", "-qm", "<b>edge</b>")
	g("merge", "--no-ff", "-qm", "merge", "side")
	end := g("rev-parse", "HEAD")
	bare := filepath.Join(root, "demo.git")
	git(t, root, "clone", "-q", "--bare", w, bare)
	if os.Getenv("P3_UI") == "1" {
		seedLoad(t, bare)
	}
	branchesAllowed := []string{"develop", "edge"}
	if os.Getenv("P3_UI") == "1" {
		branchesAllowed = append(branchesAllowed, "load", "files")
	}
	ok(t, d.AddProject(ctx, "Pricing", bare, branchesAllowed, nil))
	if os.Getenv("P3_RECHECK") == "1" && os.Getenv("P3_UI") == "1" {
		captureBrowser(t, d, nil, a, edge, w, "")
		return
	}
	id := d.state.Projects[0].Card.ID
	if os.Getenv("P4_UI") == "1" {
		l := pairP4(t, root, d)
		git(t, bare, "update-ref", "refs/heads/edge", c)
		proof := filepath.Join(root, "demo.gbbase")
		ok(t, d.ExportBasis(ctx, id, proof))
		ok(t, l.ImportBasis(id, proof))
		g("switch", "-q", "develop")
		g("reset", "--hard", a)
		bindOK(t, l, id, w)
		ok(t, l.Advertise(ctx, id, "develop"))
		msg := take(l.Preview(ctx, id, nil))(t)
		cat := take(l.Publish(ctx, msg.Digest, limit, false, false))(t)
		captureBrowser(t, d, l, a, c, "P4", cat.Path)
		return
	}
	scope := func(branch, start, last string) Scope { return take(d.Scope(ctx, id, branch, start, last))(t) }
	s := scope("develop", a, tip)
	if len(s.Files) != 6 || s.Net != 4 || s.Changes != 12 || len(s.Commits) != 3 {
		t.Fatal(s)
	}
	for _, f := range s.Files {
		if f.Count != map[string]int{"back.txt": 2, "temp.txt": 2, "empty.txt": 1, "old.txt": 2, "src/price.ts": 3, "tests/price.ts": 2}[f.Path] {
			t.Fatal(f)
		}
	}
	equal(t, scope("develop", "single", c).Base, b)
	if len(scope("develop", "single", a).Files) != 3 {
		t.Fatal("root")
	}
	if len(strings.Fields(scope("edge", "single", end).Commits[0].Parents)) != 2 {
		t.Fatal("merge")
	}
	_, err := d.Scope(ctx, id, "develop", strings.Repeat("0", 40), tip)
	rejects(t, err, "基准")
	lines := func(branch, start, last, path string, i int) Page {
		return take(d.Lines(ctx, id, branch, start, last, path, i))(t)
	}
	for path, want := range map[string]string{"src/price.ts": "v1/v4", "tests/price.ts": "/b", "old.txt": "x/"} {
		row := lines("develop", a, tip, path, 0).Rows[0]
		equal(t, row.Before+"/"+row.After, want)
	}
	for path, want := range map[string]string{"back.txt": "相同", "temp.txt": "不存在", "empty.txt": "空文件"} {
		p := lines("develop", a, tip, path, 0)
		if !strings.Contains(p.Note, want) || len(p.Rows) != 0 {
			t.Fatal(p)
		}
	}
	multi := take(d.Combined(ctx, id, "develop", a, tip, "edge"))(t)
	branches := map[string]int{}
	for _, f := range multi.Files {
		if f.Path == "src/price.ts" {
			branches[f.Branch] = f.Count
		}
	}
	if branches["develop"] != 3 || branches["edge"] != 4 {
		t.Fatal(branches)
	}
	t.Log("multi", branches)
	t.Log("T15", a, b, c, tip, s.Changes, len(s.Files), s.Net)
	es := scope("edge", edge, end)
	states := map[string]string{}
	for _, f := range es.Files {
		states[f.Path] = f.Status
	}
	for path, want := range map[string]string{"renamed": "新增", "src/price.ts": "删除", "case.txt": "新增", "back.txt": "模式变化", "side": "新增"} {
		equal(t, states[path], want)
	}
	for path, want := range map[string]string{"bad.bin": "二进制", "invalid": "编码", "big": "超过", "back.txt": "模式"} {
		p := lines("edge", edge, end, path, 0)
		if !strings.Contains(p.Note, want) || len(p.Rows) != 0 {
			t.Fatal(p.Note)
		}
	}
	now := time.Now()
	p := lines("edge", edge, end, "long.txt", 0)
	t.Log("50k first", time.Since(now))
	if p.Added != 2 || p.Deleted != 2 || p.Total != 50000 || len(p.Rows) != 256 || p.Stops[1] != 49999 {
		t.Fatal("long")
	}
	if lines("edge", edge, end, "long.txt", 49999).Rows[0].R != 50000 {
		t.Fatal("tail")
	}
	t.Log("T16/T17", states)
	if os.Getenv("P3_UI") == "1" {
		captureBrowser(t, d, nil, a, edge, w, "")
	}
}
func TestStress(t *testing.T) {
	w := t.TempDir()
	git(t, w, "init", "--bare", "-q", "--template=", "--object-format=sha1")
	seedLoad(t, w)
}
func seedLoad(t *testing.T, w string) {
	defer peakMemory(t)()
	var data strings.Builder
	for i := 1; i <= 10000; i++ {
		fmt.Fprintf(&data, "commit refs/heads/load\ncommitter A <a@example.invalid> %d +0000\ndata 1\nx\nM 100644 inline sample\ndata %d\n%d\n\n", 1700000000+i, len(fmt.Sprint(i)), i)
	}
	data.WriteString("commit refs/heads/files\ncommitter A <a@example.invalid> 1700020000 +0000\ndata 1\nx\n")
	for i := 0; i < 1000; i++ {
		fmt.Fprintf(&data, "M 100644 inline f%04d\ndata 1\na\n", i)
	}
	cmd := exec.Command("git", "fast-import", "--quiet")
	cmd.Dir = w
	cmd.Stdin = strings.NewReader(data.String() + "\ndone\n")
	if out, e := cmd.CombinedOutput(); e != nil {
		t.Fatal(e, string(out))
	}
	r := repository(w)
	for _, branch := range []string{"load", "files"} {
		tip := git(t, w, "rev-parse", branch)
		for i := 0; i < 3; i++ {
			var m runtime.MemStats
			runtime.ReadMemStats(&m)
			before := m.TotalAlloc
			now := time.Now()
			s := take(r.scope(context.Background(), "id", branch, "empty", tip))(t)
			elapsed := time.Since(now)
			runtime.ReadMemStats(&m)
			if branch == "load" && (len(s.Commits) != 10000 || s.Files[0].Count != 10000) || branch == "files" && len(s.Files) != 1000 {
				t.Fatal(branch)
			}
			t.Log(branch, len(s.Commits), len(s.Files), elapsed, "Go allocated bytes", m.TotalAlloc-before)
		}
		ctx, cancel := context.WithCancel(context.Background())
		go func() { time.Sleep(10 * time.Millisecond); cancel() }()
		now := time.Now()
		_, err := r.scope(ctx, "id", branch, "empty", tip)
		if err == nil {
			t.Fatal("cancel")
		}
		t.Log(branch, "cancel after 10ms, total", time.Since(now), err)
	}
}

func peakMemory(t *testing.T) func() {
	stop := make(chan bool)
	done := make(chan uint64)
	go func() {
		var maxHeap uint64
		ticker := time.NewTicker(100 * time.Millisecond)
		defer ticker.Stop()
		for {
			select {
			case <-ticker.C:
				var m runtime.MemStats
				runtime.ReadMemStats(&m)
				maxHeap = max(maxHeap, m.HeapAlloc)
			case <-stop:
				done <- maxHeap
				return
			}
		}
	}()
	return func() { close(stop); t.Log("Go heap peak sampled 100ms bytes", <-done) }
}
