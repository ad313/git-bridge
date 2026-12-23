package core

import (
	"archive/zip"
	"bytes"
	"context"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func TestArtifacts(t *testing.T) {
	root := t.TempDir()
	samples := take(filepath.Abs("../../samples"))(t)
	basis := filepath.Join(samples, "basis.bundle")
	repo := filepath.Join(root, "basis.git")
	git(t, root, "clone", "-q", "--bare", basis, repo)
	for _, name := range []string{"full", "delta", "catalog", "received"} {
		var b Batch
		ok(t, json.Unmarshal(readFile(t, filepath.Join(samples, name+".json")), &b))
		raw := readFile(t, filepath.Join(samples, name+".gbx"))
		if len(raw) != b.Size || fingerprint(raw) != b.Digest {
			t.Fatal("digest")
		}
		key := "server.der"
		if b.Manifest.From == "L" {
			key = "client.der"
		}
		pub := readFile(t, filepath.Join(samples, key))
		m := take(readWire(raw, pub, b.Manifest.Pair, b.Manifest.From))(t)
		equal(t, stamp(m), stamp(b.Manifest))
		z := take(zip.NewReader(bytes.NewReader(raw), int64(len(raw))))(t)
		for _, item := range m.Items {
			stream := take(z.Open(item.name()))(t)
			data := take(io.ReadAll(stream))(t)
			ok(t, stream.Close())
			path := filepath.Join(root, name+".bundle")
			ok(t, os.WriteFile(path, data, 0600))
			git(t, repo, "bundle", "verify", path)
			ok(t, verifyObjects(context.Background(), repository(repo), t.TempDir(), data, b.Objects))
			git(t, repo, "bundle", "unbundle", path)
			args := []string{"rev-list", "--objects", "--no-object-names"}
			for i, h := range item.Heads {
				args = append(args, h.Tip)
				sc := take(repository(repo).scope(context.Background(), item.Project, h.Branch, b.Ranges[i].Base, h.Tip))(t)
				equal(t, stamp(sc), stamp(b.Ranges[i]))
			}
			for _, id := range item.Requires {
				args = append(args, "^"+id)
			}
			want := strings.Fields(git(t, repo, args...))
			slices.Sort(want)
			slices.Sort(b.Objects)
			if !slices.Equal(want, b.Objects) {
				t.Fatal("object mismatch")
			}
		}
		t.Log(name, len(raw), "B", len(b.Objects), "objects", len(m.Messages), "messages", b.Digest)
		for _, bad := range []string{"manifest.json", "../outside", "manifest.sig", "payload"} {
			var buf bytes.Buffer
			out := zip.NewWriter(&buf)
			for _, file := range z.File {
				stream := take(file.Open())(t)
				v := take(io.ReadAll(stream))(t)
				ok(t, stream.Close())
				if bad == "manifest.sig" && file.Name == bad || bad == "payload" && strings.HasPrefix(file.Name, "data/") {
					v[len(v)-1] ^= 1
				}
				_, e := take(out.Create(file.Name))(t).Write(v)
				ok(t, e)
			}
			if bad == "manifest.json" || bad == "../outside" {
				_ = take(out.Create(bad))(t)
			}
			ok(t, out.Close())
			if bad == "payload" && len(m.Items) == 0 {
				continue
			}
			if _, err := readWire(buf.Bytes(), pub, m.Pair, m.From); err == nil {
				t.Fatal("unexpected acceptance", bad)
			}
		}
	}
}
