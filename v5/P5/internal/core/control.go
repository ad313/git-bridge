package core

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"github.com/google/uuid"
	"maps"
	"slices"
	"strconv"
	"strings"
)

func page(ctx context.Context, r repository, p, b, tip string, n int64) (Message, error) {
	a := Message{Project: p, Branch: b, Package: uuid.Nil.String(), Item: uuid.Nil.String(), Anchor: &tip, Kind: "have", Version: 1, Page: n, Epoch: 1}
	s, e := r.run(ctx, "rev-list", "--max-count=17", "--skip="+strconv.FormatInt(n*16, 10), tip)
	if e != nil || len(strings.Fields(s)) == 0 {
		return a, invalid
	}
	a.Oids = strings.Fields(s)
	if len(a.Oids) > 16 {
		a.Kind = "more"
		a.Oids = a.Oids[:16]
	}
	return a, nil
}
func (c *Core) Advertise(ctx context.Context, id, b string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	p, _, e := c.project(id)
	if e != nil || len(c.state.Peer) == 0 {
		return invalid
	}
	r, e := c.repository(ctx, p)
	if e != nil {
		return e
	}
	tip, e := r.branchTip(ctx, p, b)
	if e != nil {
		return e
	}
	a, e := page(ctx, r, id, b, tip, 0)
	if e != nil {
		return e
	}
	next := c.state
	x := &next.Exchange
	x.Anchors = maps.Clone(x.Anchors)
	if x.Anchors == nil {
		x.Anchors = map[string]string{}
	}
	x.Anchors[keyOf(id, b)] = tip
	if _, e = r.run(ctx, "update-ref", "refs/gitbridge/keep/"+tip, tip); e != nil {
		return e
	}
	x.Queue = append(slices.DeleteFunc(slices.Clone(x.Queue), func(m Message) bool {
		return m.Project == id && m.Branch == b && (m.Kind == "have" || m.Kind == "more")
	}), a)
	return c.save(next, "排队版本目录", id, b)
}
func (c *Core) Control(ctx context.Context, path string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	raw, e := limited(path)
	if e != nil {
		return e
	}
	from := "D"
	if c.state.Role == "D" {
		from = "L"
	}
	m, e := readWire(raw, c.state.Peer, c.state.Pair, from)
	if e != nil {
		return e
	}
	if len(m.Items) > 0 || len(m.Messages) == 0 {
		return errors.New("本阶段仅接收纯控制包")
	}
	next := c.state
	if e := c.controls(ctx, &next, m, raw); e != nil {
		return e
	}
	return c.save(next, "接收控制包", "", fmt.Sprintf("%s · %d B", m.Package, len(raw)))
}
func (c *Core) controls(ctx context.Context, next *state, m Manifest, raw []byte) error {
	var x Ledger
	v, _ := json.Marshal(next.Exchange)
	if json.Unmarshal(v, &x) != nil {
		return invalid
	}
	if x.Seen == nil {
		x.Seen = map[string]string{}
	}
	if old := x.Seen[m.Package]; old != "" {
		if old != fingerprint(raw) {
			return invalid
		}
		return nil
	}
	if m.Generation < x.Remote {
		return invalid
	}
	if m.Generation > x.Remote {
		x.Known = nil
		x.ReplySequence = nil
		x.Remote = m.Generation
		x.Queue = slices.DeleteFunc(x.Queue, func(a Message) bool { return a.Kind == "next" || a.Kind == "received" || a.Kind == "missing" })
	}
	if x.Known == nil {
		x.Known = map[string]Hold{}
	}
	for _, a := range m.Messages {
		p, _, e := c.project(a.Project)
		if e != nil || p.Disabled || !slices.Contains(p.Card.Rule.Branches, a.Branch) {
			return invalid
		}
		k := keyOf(a.Project, a.Branch)
		ids := a.Oids
		switch a.Kind {
		case "next":
			if a.Epoch != 1 || x.Anchors[k] != a.Oids[0] {
				return invalid
			}
			r, e := c.repository(ctx, p)
			if e != nil {
				return e
			}
			msg, e := page(ctx, r, a.Project, a.Branch, a.Oids[0], a.Page)
			if e != nil {
				return e
			}
			x.Queue = append(x.Queue, msg)
			continue
		case "have", "more":
			if a.Epoch != m.Generation || m.Sequence < x.Known[k].Sequence {
				continue
			}
			r, e := c.repository(ctx, p)
			if e != nil {
				return e
			}
			tip, e := r.branchTip(ctx, p, a.Branch)
			if e != nil {
				return e
			}
			ids = nil
			for _, v := range a.Oids {
				if _, e := r.endpoints(ctx, v, tip); e == nil {
					ids = append(ids, v)
				}
			}
			if len(ids) == 0 && a.Kind == "more" {
				x.Queue = append(x.Queue, Message{Kind: "next", Project: a.Project, Branch: a.Branch, Oids: []string{*a.Anchor}, Page: a.Page + 1, Epoch: m.Generation, Version: 1, Package: uuid.Nil.String(), Item: uuid.Nil.String()})
			}
		case "received", "missing":
			found := false
			var sentSequence int64
			for j, b := range x.Sent {
				if b.Manifest.Package != a.Package || a.Epoch != b.Manifest.Generation {
					continue
				}
				if _, e = c.original(b); e != nil {
					return e
				}
				for _, i := range b.Manifest.Items {
					if i.Id == a.Item && i.Project == a.Project {
						for _, h := range i.Heads {
							if h.Branch == a.Branch && (a.Kind == "missing" || h.Tip == a.Oids[0]) {
								found = true
								sentSequence = b.Manifest.Sequence
								if x.Sent[j].Replies[k] == "received" {
									ids = nil
									continue
								}
								x.Sent[j].Replies[k] = a.Kind
							}
						}
					}
				}
			}
			if !found {
				return invalid
			}
			if ids == nil || sentSequence < x.ReplySequence[k] || m.Sequence < x.Known[k].Sequence {
				continue
			}
			if x.ReplySequence == nil {
				x.ReplySequence = map[string]int64{}
			}
			x.ReplySequence[k] = sentSequence
		default:
			return invalid
		}
		if a.Kind == "missing" {
			ids = []string{}
		}
		if m.Sequence > x.Known[k].Sequence || (a.Kind == "received" && m.Sequence == x.Known[k].Sequence) {
			x.Known[k] = Hold{m.Sequence, ids}
		}
	}
	x.Seen[m.Package] = fingerprint(raw)
	next.Exchange = x
	return nil
}
