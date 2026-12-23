package core

import (
	"context"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestAlignmentAndMemory(t *testing.T) {
	w := t.TempDir()
	git(t, w, "init", "-q", "--template=", "--object-format=sha1")
	blob := func(body string) Object {
		cmd := exec.Command("git", "hash-object", "-w", "--stdin")
		cmd.Dir = w
		cmd.Stdin = strings.NewReader(body)
		return Object{"100644", strings.TrimSpace(string(take(cmd.Output())(t))), len(body)}
	}
	ctx := context.Background()
	r := repository(w)
	for _, count := range []int{10000, 50000} {
		mid := strings.Repeat("context\n", count-2)
		a, b := blob("removed\n"+mid+"end\n"), blob(mid+"inserted\nend\n")
		makeFile(t, w, "dirty", "local-only")
		var m runtime.MemStats
		runtime.GC()
		runtime.ReadMemStats(&m)
		before := m.TotalAlloc
		start := time.Now()
		p := take(r.compare(ctx, a, b))(t)
		elapsed := time.Since(start)
		runtime.ReadMemStats(&m)
		if len(p.Rows) != count+1 || p.Rows[0].R != 0 || p.Rows[count-1].L != 0 || p.Rows[count].R != count || p.Rows[count].Before != "end\n" || p.Added != 1 || p.Deleted != 1 || len(p.Stops) != 2 {
			t.Fatal("misaligned")
		}
		if m.TotalAlloc-before > 96<<20 {
			t.Fatal("allocation budget")
		}
		t.Log("rows", count, "incremental allocated bytes", m.TotalAlloc-before, "elapsed", elapsed)
		equal(t, string(take(os.ReadFile(w+"/dirty"))(t)), "local-only")
		cancelCtx, cancel := context.WithCancel(ctx)
		go func() { time.Sleep(10 * time.Millisecond); cancel() }()
		now := time.Now()
		_, err := r.compare(cancelCtx, a, b)
		if err == nil {
			t.Fatal("unexpected completion")
		}
		t.Log("cancel after 10ms, total", time.Since(now))
	}
}
