package core

import (
	"archive/zip"
	"bytes"
	"crypto"
	"crypto/rsa"
	"crypto/sha256"
	"crypto/x509"
	"errors"
	"io"
	"slices"
	"strings"
	"time"
)

type Head struct {
	Branch, Tip string
	Expected    *string
	Target      string `json:",omitempty"`
	Base        string `json:",omitempty"`
}
type Item struct {
	Id, Project string
	Revision    int
	Heads       []Head
	Requires    []string
	Size        int
	Hash        string
}

func (i Item) name() string { return "data/" + strings.ReplaceAll(i.Id, "-", "") + ".bundle" }

type Message struct {
	Kind, Project, Branch string
	Oids                  []string
	Package, Item         string
	Page, Epoch, Version  int64
	Anchor                *string
}
type Manifest struct {
	Package, Pair, From, To string
	Generation, Sequence    int64
	Created                 time.Time
	Items                   []Item
	Messages                []Message
	Schema                  int
	Format                  string
}

const limit = 256 << 20

var invalid = errors.New("交接包签名、方向、摘要或范围无效")

func bundleHeader(b []byte, heads []Head) ([]string, error) {
	front, pack, ok := bytes.Cut(b, []byte("\n\n"))
	if !ok || !bytes.HasPrefix(pack, []byte("PACK")) || len(front) > 1<<20 {
		return nil, invalid
	}
	lines := strings.Split(string(front), "\n")
	if lines[0] != "# v2 git bundle" {
		return nil, invalid
	}
	refs := map[string]bool{}
	for _, h := range heads {
		refs[h.Tip+" refs/heads/"+h.Branch] = true
	}
	req := []string{}
	for _, line := range lines[1:] {
		if strings.HasPrefix(line, "-") {
			oid, _, _ := strings.Cut(line[1:], " ")
			if !oidRule.MatchString(oid) {
				return nil, invalid
			}
			req = append(req, oid)
		} else if refs[line] {
			delete(refs, line)
		} else {
			return nil, invalid
		}
	}
	if len(refs) > 0 {
		return nil, invalid
	}
	return req, nil
}
func readWire(raw, key []byte, pair, from string) (Manifest, error) {
	var m Manifest
	if len(raw) > limit {
		return m, invalid
	}
	z, e := zip.NewReader(bytes.NewReader(raw), int64(len(raw)))
	if e != nil || len(z.File) > 66 {
		return m, invalid
	}
	entries := map[string][]byte{}
	left := limit
	for _, f := range z.File {
		max := left
		if f.Name == "manifest.json" {
			max = min(max, 1<<20)
		}
		if f.Name == "manifest.sig" {
			max = min(max, 1024)
		}
		if _, ok := entries[f.Name]; ok || !f.Mode().IsRegular() || f.ExternalAttrs&1024 != 0 || f.UncompressedSize64 > uint64(max) {
			return m, invalid
		}
		r, e := f.Open()
		if e != nil {
			return m, invalid
		}
		v, e := io.ReadAll(io.LimitReader(r, int64(f.UncompressedSize64)+1))
		r.Close()
		if e != nil || uint64(len(v)) != f.UncompressedSize64 {
			return m, invalid
		}
		left -= len(v)
		entries[f.Name] = v
	}
	data := entries["manifest.json"]
	sum := sha256.Sum256(data)
	pk, _ := x509.ParsePKIXPublicKey(key)
	pub, ok := pk.(*rsa.PublicKey)
	if !ok || rsa.VerifyPKCS1v15(pub, crypto.SHA256, sum[:], entries["manifest.sig"]) != nil || decode(data, &m) != nil {
		return m, invalid
	}
	if !validID(m.Package) || !validID(pair) || m.Pair != pair || m.From != from || !(from == "D" && m.To == "L" || from == "L" && m.To == "D") || m.Created.IsZero() || m.Schema != 1 || m.Format != "sha1" || m.Generation < 1 || m.Sequence < 1 || m.Items == nil || m.Messages == nil || len(m.Messages) > 1024 || len(entries) != len(m.Items)+2 {
		return m, invalid
	}
	projects := map[string]bool{}
	for _, i := range m.Items {
		b := entries[i.name()]
		delete(entries, i.name())
		if !validID(i.Id) || !validID(i.Project) || projects[i.Project] || i.Revision < 1 || len(i.Heads) < 1 || len(i.Heads) > 64 || len(b) != i.Size || fingerprint(b) != i.Hash {
			return m, invalid
		}
		projects[i.Project] = true
		seen := map[string]bool{}
		for _, h := range i.Heads {
			k := strings.ToUpper(h.Branch)
			if seen[k] || !validBranch(h.Branch) || !oidRule.MatchString(h.Tip) || h.Expected != nil && !oidRule.MatchString(*h.Expected) || (h.Target != "" || h.Base != "") && !(from == "L" && validBranch(h.Target) && oidRule.MatchString(h.Base) && h.Expected != nil) {
				return m, invalid
			}
			seen[k] = true
		}
		req, e := bundleHeader(b, i.Heads)
		if e != nil || i.Requires == nil || !slices.Equal(req, i.Requires) {
			return m, invalid
		}
	}
	for _, a := range m.Messages {
		if !validID(a.Project) || !validBranch(a.Branch) || a.Oids == nil || len(a.Oids) > 16 || a.Page < 0 || a.Page > 100000 || a.Version < 1 {
			return m, invalid
		}
		for _, id := range a.Oids {
			if !oidRule.MatchString(id) {
				return m, invalid
			}
		}
		switch a.Kind {
		case "have", "more":
			if len(a.Oids) == 0 || a.Anchor == nil || !oidRule.MatchString(*a.Anchor) {
				return m, invalid
			}
		case "next":
			if a.Page == 0 || len(a.Oids) != 1 {
				return m, invalid
			}
		case "received", "included", "pushed", "missing":
			if !validID(a.Package) || !validID(a.Item) || a.Epoch < 1 || a.Kind != "missing" && len(a.Oids) != 1 {
				return m, invalid
			}
		default:
			return m, invalid
		}
	}
	return m, nil
}
