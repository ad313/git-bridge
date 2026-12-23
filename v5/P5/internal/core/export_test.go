package core

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/rand"
	"encoding/json"
	"github.com/google/uuid"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
)

func pairP4(t *testing.T, root string, d *Core) *Core {
	l := newDevice(t, filepath.Join(root, "peer"), "L")
	for _, kind := range []string{"invite", "reply", "grant"} {
		a, b := d, l
		if kind == "reply" {
			a, b = b, a
		}
		path := filepath.Join(root, kind+".gbpair")
		ok(t, a.ExportCard(path, kind))
		importOK(t, b, path, kind)
	}
	return l
}
func TestP4(t *testing.T) {
	ctx := context.Background()
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "sender"), "D")
	w, bare := fixture(t, root, "Pricing")
	a := git(t, w, "rev-parse", "develop")
	blob := make([]byte, 32768)
	_, e := rand.Read(blob)
	ok(t, e)
	makeFile(t, w, "data.bin", string(blob))
	git(t, w, "add", ".")
	git(t, w, "commit", "-qm", "A · 共同版本")
	base := git(t, w, "rev-parse", "HEAD")
	for _, br := range []string{"develop", "review"} {
		if br == "review" {
			git(t, w, "switch", "-qC", "review", base)
		}
		makeFile(t, w, "首页.txt", br)
		git(t, w, "add", ".")
		git(t, w, "commit", "-qm", "修改首页 · "+br)
		git(t, w, "push", "-qf", bare, br)
	}
	branches := []string{"develop", "review"}
	ok(t, d.AddProject(ctx, "Pricing", bare, branches, nil))
	id := d.state.Projects[0].Card.ID
	l := pairP4(t, root, d)
	preview := func(bs ...string) Batch { return take(d.Preview(ctx, id, bs))(t) }
	reject := func(b Batch, n int, full, over bool) {
		_, err := d.Publish(ctx, b.Digest, n, full, over)
		if err == nil {
			t.Fatal("published without consent")
		}
		t.Log("拒绝", err)
	}
	if preview().Size != 0 {
		t.Fatal("empty")
	}
	single := preview("develop")
	other := preview("review")
	multi := preview(branches...)
	if len(multi.Ranges) != 2 || len(multi.Objects) >= len(single.Objects)+len(other.Objects) {
		t.Fatal("union")
	}
	for _, s := range multi.Ranges {
		seen := 0
		for _, f := range s.Files {
			if f.Path == "首页.txt" {
				seen++
			}
		}
		if seen != 1 {
			t.Fatal("path")
		}
	}
	t.Log("T05 objects", len(single.Objects), len(other.Objects), "union", len(multi.Objects))
	reject(multi, limit, false, false)
	reject(multi, 1, true, false)
	reject(multi, 1, false, true)
	d.CancelExport()
	reject(multi, 1, true, true)
	if len(d.Outbox()) != 0 {
		t.Fatal("cancel")
	}
	stale := preview("develop")
	git(t, bare, "update-ref", "refs/heads/develop", a)
	reject(stale, limit, true, true)
	git(t, bare, "update-ref", "refs/heads/develop", stale.Ranges[0].Tip)
	stale = preview("develop")
	d.state.Projects[0].Card.Rule.Revision++
	reject(stale, limit, true, true)
	d.state.Projects[0].Card.Rule.Revision--
	stale = preview("develop")
	d.draft.raw[80] ^= 1
	reject(stale, limit, true, true)
	stale = preview("develop")
	d.state.Exchange.Queue = []Message{{Kind: "next"}}
	reject(stale, limit, true, true)
	d.state.Exchange.Queue = nil
	stale = preview("develop")
	_, e = d.db.Exec("PRAGMA max_page_count=1")
	ok(t, e)
	reject(stale, limit, true, true)
	_, e = d.db.Exec("PRAGMA max_page_count=1073741823")
	ok(t, e)
	if _, e = os.Stat(stale.Path); !os.IsNotExist(e) || len(d.Outbox()) != 0 {
		t.Fatal("disk full")
	}
	t.Log("T06/T19 cancel, tip, rule, digest, queue and SQLite capacity")
	multi = preview(branches...)
	full := take(d.Publish(ctx, multi.Digest, 1, true, true))(t)
	// Queue fixture as if an earlier peer delivery had already been pinned.
	d.state.Exchange.Queue = []Message{{Kind: "received", Project: id, Branch: "develop", Oids: []string{base}, Package: uuid.NewString(), Item: uuid.NewString(), Version: 1, Epoch: 1}}
	piggy := preview("develop")
	if len(piggy.Manifest.Items) != 1 || len(piggy.Manifest.Messages) != 1 {
		t.Fatal("piggyback")
	}
	d.CancelExport()
	d.state.Exchange.Queue = nil
	t.Log("signed mixed draft has one receipt and one bundle")
	proof := filepath.Join(root, "history.gbbase")
	ok(t, d.ExportBasis(ctx, id, proof))
	ok(t, l.ImportBasis(id, proof))
	git(t, w, "switch", "-q", "develop")
	git(t, w, "reset", "--hard", base)
	git(t, w, "branch", "-f", "review", base)
	bindOK(t, l, id, w)
	for _, br := range branches {
		ok(t, l.Advertise(ctx, id, br))
	}
	send := func() Batch {
		m := take(l.Preview(ctx, id, nil))(t)
		v := take(l.Publish(ctx, m.Digest, limit, false, false))(t)
		ok(t, d.Control(ctx, v.Path))
		ok(t, d.Control(ctx, v.Path))
		return v
	}
	catalog := send()
	delta := preview(branches...)
	if delta.Full || delta.Size >= full.Size || len(delta.Objects) != 6 {
		t.Fatal("increment", delta.Size, len(delta.Objects))
	}
	reject(delta, 1, false, false)
	d.CancelExport()
	delta = preview(branches...)
	diff := take(d.Publish(ctx, delta.Digest, 1, false, true))(t)
	for j, s := range diff.Ranges {
		equal(t, s.Base, base)
		equal(t, s.Tip, full.Ranges[j].Tip)
		if len(s.Files) != 1 || len(s.Commits) != 1 {
			t.Fatal(s)
		}
	}
	it := diff.Manifest.Items[0]
	for _, h := range it.Heads {
		l.state.Exchange.Queue = append(l.state.Exchange.Queue, Message{Kind: "received", Branch: h.Branch, Project: id, Package: diff.Manifest.Package, Item: it.Id, Epoch: 1, Version: 1, Oids: []string{h.Tip}})
	}
	receipt := send()
	if len(receipt.Manifest.Items) != 0 || preview(branches...).Size != 0 || len(d.state.Exchange.Queue) > 0 {
		t.Fatal("receipt loop")
	}
	t.Log("T06 signed receipt, re-read, zero output after confirmation")
	ok(t, os.Remove(diff.Path))
	d.Close()
	reopened := take(Open(d.root))(t)
	defer reopened.Close()
	equal(t, fingerprint(readFile(t, diff.Path)), diff.Digest)
	_ = take(reopened.Retrieve(diff.Manifest.Package, true))(t)
	again := take(reopened.Retrieve(diff.Manifest.Package, false))(t)
	equal(t, fingerprint(readFile(t, again)), diff.Digest)
	last := reopened.Outbox()[1]
	if last.Transferred == "" || len(last.Replies) != 2 || stamp(last.Ranges) != stamp(delta.Ranges) {
		t.Fatal("ledger")
	}
	t.Log("restart recovered file, immutable ranges, verified duplicate, independent statuses")
	raw := readFile(t, full.Path)
	var buf bytes.Buffer
	z := zip.NewWriter(&buf)
	for range 2 {
		_, e = z.Create("manifest.json")
		ok(t, e)
	}
	ok(t, z.Close())
	if _, e := readWire(buf.Bytes(), d.state.Public, d.state.Pair, "D"); e == nil {
		t.Fatal("duplicate")
	}
	if _, e := readWire(raw, d.state.Public, uuid.NewString(), "D"); e == nil {
		t.Fatal("pair")
	}
	if os.Getenv("P4_SAMPLES") == "1" {
		out := "../../samples"
		ok(t, os.MkdirAll(out, 0700))
		for name, b := range map[string]Batch{"full": full, "delta": diff, "catalog": catalog, "received": receipt} {
			payload := readFile(t, b.Path)
			if len(payload) != b.Size || fingerprint(payload) != b.Digest {
				t.Fatal("size")
			}
			makeFile(t, out, name+".gbx", string(payload))
			b.Path = name + ".gbx"
			body := take(json.MarshalIndent(b, "", "  "))(t)
			makeFile(t, out, name+".json", string(body))
			t.Log(name, b.Size, "B", len(b.Objects), "objects", b.Digest)
		}
		makeFile(t, out, "server.der", string(d.state.Public))
		makeFile(t, out, "client.der", string(l.state.Public))
		git(t, w, "bundle", "create", filepath.Join(root, "basis.bundle"), "refs/heads/develop", "refs/heads/review")
		makeFile(t, out, "basis.bundle", string(readFile(t, filepath.Join(root, "basis.bundle"))))
	}

}

func TestInterrupted(t *testing.T) {
	if root := os.Getenv("P4_CRASH_LAB"); root != "" && filepath.Base(root) == "state" && filepath.Base(filepath.Dir(root)) == "001" && filepath.Dir(filepath.Dir(filepath.Dir(root))) == filepath.Clean(os.TempDir()) {
		d := take(Open(root))(t)
		ctx := context.Background()
		b := take(d.Preview(ctx, d.state.Projects[0].Card.ID, []string{"develop"}))(t)
		if os.Getenv("P4_EXIT_STAGE") == "trial" {
			os.Exit(41)
		}
		// Simulate the exact durable boundary before the outbox rename.
		next := d.state
		next.Exchange.Sequence++
		next.Exchange.Sent = append(next.Exchange.Sent, b)
		ok(t, d.saveBatch(next, "生成交接包", b.Project, b.Manifest.Package, d.draft))
		os.Exit(42)
	}
	if os.Getenv("P4_CRASH_LAB") != "" {
		t.Fatal("unexpected lab path")
	}
	root := t.TempDir()
	_, bare := fixture(t, root, "Crash")
	d := newDevice(t, filepath.Join(root, "state"), "D")
	ok(t, d.AddProject(context.Background(), "Crash", bare, []string{"develop"}, nil))
	pairP4(t, root, d)
	d.Close()
	for i, stage := range []string{"trial", "commit"} {
		cmd := exec.Command(os.Args[0], "-test.run=^TestInterrupted$")
		cmd.Env = append(os.Environ(), "P4_CRASH_LAB="+d.root, "P4_EXIT_STAGE="+stage)
		output, e := cmd.CombinedOutput()
		if e == nil || cmd.ProcessState.ExitCode() != 41+i {
			t.Fatal(e, string(output))
		}
		files := take(filepath.Glob(filepath.Join(d.root, "outbox", "*.gbx")))(t)
		if len(files) != 0 {
			t.Fatal("premature publication")
		}
		c := take(Open(d.root))(t)
		box := c.Outbox()
		if len(box) != i {
			t.Fatal("state mismatch")
		}
		if i == 1 {
			equal(t, fingerprint(readFile(t, box[0].Path)), box[0].Digest)
		}
		c.Close()
		t.Log(stage, "exit", 41+i, "recovered", len(box))
	}
}
