package core

import (
	"archive/zip"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"github.com/google/uuid"
	"golang.org/x/sys/windows"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

type Hold struct {
	Sequence int64
	Oids     []string
}
type Ledger struct {
	ReplySequence    map[string]int64
	Sequence, Remote int64
	Known            map[string]Hold
	Queue            []Message
	Sent             []Batch
	Seen             map[string]string
	Anchors          map[string]string
}
type Batch struct {
	Manifest                                 Manifest
	Project, Name, Digest, Path, Transferred string
	Size, Estimate                           int
	Full                                     bool
	Ranges                                   []Scope
	Replies                                  map[string]string
	Objects                                  []string
	Reasons                                  []string
}
type draftGBX struct {
	Batch
	raw   []byte
	guard string
	tips  map[string]string
}

func keyOf(p, b string) string { return p + "/" + b }
func stamp(v any) string       { b, _ := json.Marshal(v); return fingerprint(b) }
func (c *Core) Preview(ctx context.Context, id string, branches []string) (Batch, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.draft = nil
	var b Batch
	if len(c.state.Peer) == 0 {
		return b, errors.New("请先完成配对")
	}
	x := c.state.Exchange
	m := Manifest{Package: uuid.NewString(), Pair: c.state.Pair, Generation: 1, Sequence: x.Sequence + 1, Created: time.Now().UTC(), From: c.state.Role, To: "L", Schema: 1, Format: "sha1", Items: []Item{}, Messages: append([]Message{}, x.Queue...)}
	if m.From == "L" {
		m.To = "D"
		if len(branches) > 0 {
			return b, errors.New("客户端仅发送控制消息")
		}
	}
	for _, a := range m.Messages {
		p, _, e := c.project(a.Project)
		if e != nil || p.Disabled || !slices.Contains(p.Card.Rule.Branches, a.Branch) {
			return b, invalid
		}
	}
	tips := map[string]string{}
	b.Project = id
	b.Replies = map[string]string{}
	var payload []byte
	if len(branches) > 0 {
		p, _, e := c.project(id)
		if e != nil {
			return b, e
		}
		r, e := c.repository(ctx, p)
		if e != nil {
			return b, e
		}
		b.Name = p.Name
		it := Item{Id: uuid.NewString(), Project: id, Revision: p.Card.Rule.Revision}
		args := []string{}
		exclude := []string{}
		for _, branch := range branches {
			tip, e := r.branchTip(ctx, p, branch)
			if e != nil || tips[branch] != "" {
				return b, invalid
			}
			tips[branch] = tip
			h := Head{Branch: branch, Tip: tip}
			base := "empty"
			hold, known := x.Known[keyOf(id, branch)]
			for _, v := range hold.Oids {
				if _, e = r.endpoints(ctx, v, tip); e == nil {
					base = v
					h.Expected = &v
					break
				}
			}
			if base == tip {
				continue
			}
			if base == "empty" {
				why := "首次或未收到共同版本"
				if known {
					why = "原基线缺失或不可达"
				}
				b.Reasons = append(b.Reasons, branch+" · "+why)
			}
			sc, e := r.scope(ctx, id, branch, base, tip)
			if e != nil {
				return b, e
			}
			b.Ranges = append(b.Ranges, sc)
			it.Heads = append(it.Heads, h)
			args = append(args, "refs/heads/"+branch)
		}
		if len(args) > 0 {
			for _, br := range p.Card.Rule.Branches {
				for _, v := range x.Known[keyOf(id, br)].Oids {
					if slices.Contains(exclude, "^"+v) {
						continue
					}
					use := false
					for _, h := range it.Heads {
						if _, e := r.endpoints(ctx, h.Tip, v); e == nil {
							use = false
							break
						}
						if _, e := r.endpoints(ctx, v, h.Tip); e == nil {
							use = true
						}
					}
					if use {
						exclude = append(exclude, "^"+v)
					}
				}
			}
			args = append(args, exclude...)
			dir, e := os.MkdirTemp(c.root, "trial-")
			if e != nil {
				return b, e
			}
			defer os.RemoveAll(dir)
			path := filepath.Join(dir, "code.bundle")
			if _, e = r.run(ctx, append([]string{"bundle", "create", "--version=2", path}, args...)...); e != nil {
				return b, e
			}
			if _, e = r.run(ctx, "bundle", "verify", path); e != nil {
				return b, e
			}
			payload, e = limited(path)
			if e != nil {
				return b, e
			}
			it.Size = len(payload)
			it.Hash = fingerprint(payload)
			it.Requires, e = bundleHeader(payload, it.Heads)
			if e != nil {
				return b, e
			}
			b.Full = len(it.Requires) == 0
			list, e := r.run(ctx, append([]string{"rev-list", "--objects", "--no-object-names"}, args...)...)
			if e != nil {
				return b, e
			}
			b.Objects = strings.Fields(list)
			if e = verifyObjects(ctx, r, dir, payload, b.Objects); e != nil {
				return b, e
			}

			m.Items = append(m.Items, it)
			b.Estimate = len(payload)
		}
	}
	if len(m.Items)+len(m.Messages) == 0 {
		return Batch{}, nil
	}
	b.Manifest = m
	data, e := json.Marshal(m)
	if e != nil {
		return b, e
	}
	sig, e := c.identity.signMode(data, 2)
	if e != nil {
		return b, e
	}
	var buf bytes.Buffer
	z := zip.NewWriter(&buf)
	add := func(name string, v []byte) error {
		w, e := z.CreateHeader(&zip.FileHeader{Name: name, Method: zip.Store})
		if e == nil {
			_, e = w.Write(v)
		}
		return e
	}
	if e = add("manifest.json", data); e == nil {
		e = add("manifest.sig", sig)
	}
	if e == nil && payload != nil {
		e = add(m.Items[0].name(), payload)
	}
	if e != nil {
		return b, e
	}
	if e = z.Close(); e != nil {
		return b, e
	}
	if _, e = readWire(buf.Bytes(), c.state.Public, c.state.Pair, m.From); e != nil {
		return b, e
	}
	b.Size = buf.Len()
	b.Digest = fingerprint(buf.Bytes())
	b.Path = filepath.Join(c.root, "outbox", m.Package+".gbx")
	c.draft = &draftGBX{b, buf.Bytes(), stamp(c.state), tips}
	return b, nil
}
func limited(path string) ([]byte, error) {
	s, e := os.Stat(path)
	if e != nil || !s.Mode().IsRegular() || s.Size() > limit {
		return nil, invalid
	}
	return os.ReadFile(path)
}
func (c *Core) CancelExport() { c.mu.Lock(); defer c.mu.Unlock(); c.draft = nil }
func (c *Core) Publish(ctx context.Context, digest string, budget int, full, over bool) (Batch, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	d := c.draft
	var zero Batch
	stale := errors.New("来源、规则、消息或草稿已变化，请重新预览")
	if d == nil || digest != d.Digest {
		return zero, stale
	}
	if d.Full && !full {
		return zero, errors.New("请单独确认全量")
	}
	if budget < 0 || d.Size > budget && !over {
		return zero, errors.New("请确认超预算")
	}
	c.draft = nil
	if stamp(c.state) != d.guard || fingerprint(d.raw) != digest {
		return zero, stale
	}
	if _, e := readWire(d.raw, c.state.Public, c.state.Pair, c.state.Role); e != nil {
		return zero, e
	}
	if len(d.tips) > 0 {
		p, _, e := c.project(d.Project)
		if e != nil {
			return zero, stale
		}
		r, e := c.repository(ctx, p)
		if e != nil {
			return zero, e
		}
		for br, tip := range d.tips {
			v, e := r.branchTip(ctx, p, br)
			if e != nil || v != tip {
				return zero, stale
			}
		}
	}
	next := c.state
	next.Exchange.Sequence++
	next.Exchange.Queue = nil
	next.Exchange.Sent = append(slices.Clone(next.Exchange.Sent), d.Batch)
	if e := c.saveBatch(next, "生成交接包", d.Project, fmt.Sprintf("%s · %d B", d.Manifest.Package, d.Size), d); e != nil {
		return zero, e
	}
	if e := materialize(d.Batch, d.raw); e != nil {
		return d.Batch, errors.New("原件已登记，输出失败，请检查空间并从发件箱重取")
	}
	return d.Batch, nil
}
func materialize(b Batch, data []byte) error {
	path, e := localPath(b.Path)
	if e != nil {
		return e
	}
	if fingerprint(data) != b.Digest {
		return invalid
	}
	if e = os.MkdirAll(filepath.Dir(path), 0700); e != nil {
		return e
	}
	if old, err := limited(path); err == nil {
		if fingerprint(old) == b.Digest {
			return nil
		}
		return invalid
	}
	f, e := os.CreateTemp(filepath.Dir(path), ".publishing-")
	if e != nil {
		return e
	}
	defer os.Remove(f.Name())
	_, e = f.Write(data)
	if e = errors.Join(e, f.Sync(), f.Close()); e != nil {
		return e
	}
	check, e := limited(f.Name())
	if e != nil || fingerprint(check) != b.Digest {
		return invalid
	}
	return windows.MoveFileEx(utf16(f.Name()), utf16(path), windows.MOVEFILE_WRITE_THROUGH)
}
func (c *Core) original(b Batch) ([]byte, error) {
	var raw []byte
	if e := c.db.QueryRow("SELECT raw FROM originals WHERE id=?", b.Manifest.Package).Scan(&raw); e != nil || fingerprint(raw) != b.Digest {
		return nil, invalid
	}
	_, e := readWire(raw, c.state.Public, c.state.Pair, c.state.Role)
	return raw, e
}
func (c *Core) restoreOut() error {
	if _, e := c.db.Exec("CREATE TABLE IF NOT EXISTS originals(id TEXT PRIMARY KEY,raw BLOB NOT NULL)"); e != nil {
		return e
	}
	for _, b := range c.state.Exchange.Sent {
		if _, e := os.Stat(b.Path); os.IsNotExist(e) {
			if raw, e := c.original(b); e == nil {
				_ = materialize(b, raw)
			}
		}
	}
	return nil
}
func (c *Core) Outbox() []Batch {
	c.mu.Lock()
	defer c.mu.Unlock()
	return append([]Batch{}, c.state.Exchange.Sent...)
}
func (c *Core) Retrieve(id string, mark bool) (string, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	next := c.state
	next.Exchange.Sent = slices.Clone(next.Exchange.Sent)
	for i, b := range next.Exchange.Sent {
		if b.Manifest.Package != id {
			continue
		}
		raw, e := c.original(b)
		if e != nil {
			return "", e
		}
		op := "重取原件"
		if mark {
			old, e := limited(b.Path)
			if e != nil || fingerprint(old) != b.Digest {
				return "", invalid
			}
			op = "标记已转交"
			if b.Transferred == "" {
				next.Exchange.Sent[i].Transferred = time.Now().Format(time.RFC3339)
			}
		} else {
			if _, e := os.Stat(b.Path); e == nil {
				b.Path = filepath.Join(c.root, "outbox", id+"-"+uuid.NewString()+".gbx")
			}
			if e = materialize(b, raw); e != nil {
				return "", e
			}
		}
		return b.Path, c.save(next, op, b.Project, fmt.Sprintf("%s · %d B", id, b.Size))
	}
	return "", invalid
}
