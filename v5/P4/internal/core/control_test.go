package core

import (
	"context"
	"github.com/google/uuid"
	"path/filepath"
	"strings"
	"testing"
)

func TestControlOrder(t *testing.T) {
	root := t.TempDir()
	ctx := context.Background()
	_, repo := fixture(t, root, "Order")
	d := newDevice(t, filepath.Join(root, "D"), "D")
	ok(t, d.AddProject(ctx, "Order", repo, []string{"develop", "review"}, nil))
	l := pairP4(t, root, d)
	id := d.state.Projects[0].Card.ID
	k := keyOf(id, "review")
	tip := git(t, repo, "rev-parse", "review")
	base := git(t, repo, "rev-parse", "develop")
	link := func(a Message) Batch {
		l.state.Exchange.Queue = []Message{a}
		trial := take(l.Preview(ctx, id, nil))(t)
		return take(l.Publish(ctx, trial.Digest, limit, false, false))(t)
	}
	have := func(oid string) Message {
		return Message{Kind: "have", Project: id, Branch: "review", Oids: []string{oid}, Package: uuid.Nil.String(), Item: uuid.Nil.String(), Epoch: 1, Version: 1, Anchor: &oid}
	}
	old := link(have(base))
	newer := link(have(tip))
	ok(t, d.Control(ctx, newer.Path))
	ok(t, d.Control(ctx, old.Path))
	ok(t, d.Control(ctx, newer.Path))
	equal(t, d.state.Exchange.Known[k].Oids[0], tip)
	if len(d.state.Exchange.Seen) != 2 {
		t.Fatal("dedup")
	}
	t.Log("out-of-order and replay retained newer shared tip")
	msg := have(strings.Repeat("a", 40))
	msg.Kind = "more"
	next := link(msg)
	ok(t, d.Control(ctx, next.Path))
	if len(d.state.Exchange.Queue) != 1 || d.state.Exchange.Queue[0].Page != 1 || d.state.Exchange.Queue[0].Kind != "next" {
		t.Fatal("page")
	}
	mixed := take(d.Preview(ctx, id, []string{"review"}))(t)
	if !mixed.Full || len(mixed.Reasons) == 0 || len(mixed.Manifest.Messages) != 1 {
		t.Fatal("lost base")
	}
	if _, e := d.Publish(ctx, mixed.Digest, limit, false, true); e == nil {
		t.Fatal("silent full")
	}
	d.CancelExport()
	t.Log("lost common history requests next page, full requires explicit consent")
	bad := link(Message{Kind: "received", Project: id, Branch: "review", Package: uuid.NewString(), Item: uuid.NewString(), Oids: []string{tip}, Epoch: 1, Version: 1})
	before := stamp(d.state)
	if d.Control(ctx, bad.Path) == nil || before != stamp(d.state) {
		t.Fatal("unmatched receipt")
	}
	if d.Control(ctx, mixed.Path) == nil {
		t.Fatal("cancelled trial exists")
	}
	t.Log("unmatched signed receipt rejected without mutation")
}
