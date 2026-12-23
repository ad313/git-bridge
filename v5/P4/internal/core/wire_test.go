package core

import (
	"fmt"
	"testing"
)

func TestWireP0(t *testing.T) {
	for n := 4; n <= 7; n++ {
		card := 1
		if n == 5 {
			card = 2
		}
		s := envelope{}
		ok(t, decode(readFile(t, fmt.Sprintf("../../../P0/samples/%d.gbpair", card)), &s))
		var a Card
		ok(t, decode(s.Data, &a))
		ok(t, verify(s, a.Key))
		raw := readFile(t, fmt.Sprintf("../../../P0/samples/%d.gbx", n))
		m := take(readWire(raw, a.Key, a.Pair, a.Role))(t)
		t.Log(n, m.From, m.To, len(raw), len(m.Items), len(m.Messages))
		raw[80] ^= 1
		if _, e := readWire(raw, a.Key, a.Pair, a.Role); e == nil {
			t.Fatal("tamper")
		}
	}
}
