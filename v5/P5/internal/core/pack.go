package core

import (
	"bytes"
	"context"
	"encoding/binary"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
)

// A thin pack may gain local delta bases during indexing. Only original offsets count.
func verifyObjects(ctx context.Context, r repository, dir string, payload []byte, want []string) error {
	_, pack, ok := bytes.Cut(payload, []byte("\n\n"))
	if !ok || len(pack) < 12 {
		return invalid
	}
	n := int(binary.BigEndian.Uint32(pack[8:12]))
	if n == 0 || n > 500000 || n != len(want) {
		return invalid
	}
	q := repository(dir)
	if _, e := q.run(ctx, "init", "--bare", "--template=", "--object-format=sha1"); e != nil {
		return e
	}
	if e := os.MkdirAll(filepath.Join(dir, "objects", "info"), 0700); e != nil {
		return e
	}
	if e := os.WriteFile(filepath.Join(dir, "objects", "info", "alternates"), []byte(filepath.ToSlash(filepath.Join(string(r), "objects"))+"\n"), 0600); e != nil {
		return e
	}
	output, e := q.pipe(ctx, bytes.NewReader(pack), "index-pack", "--strict", "--fix-thin", "--stdin", "--max-input-size=268435456")
	if e != nil {
		return e
	}
	fields := strings.Fields(output)
	if len(fields) == 0 {
		return invalid
	}
	hash := fields[len(fields)-1]
	if !oidRule.MatchString(hash) {
		return invalid
	}
	lines, e := q.line(ctx, "verify-pack", "-v", "objects/pack/pack-"+hash+".idx")
	if e != nil {
		return e
	}
	type row struct {
		oid          string
		size, offset int
	}
	var rows []row
	for _, line := range strings.Split(lines, "\n") {
		f := strings.Fields(line)
		if len(f) < 5 || !oidRule.MatchString(f[0]) {
			continue
		}
		size, e := strconv.Atoi(f[2])
		if e != nil {
			return invalid
		}
		offset, e := strconv.Atoi(f[4])
		if e != nil {
			return invalid
		}
		rows = append(rows, row{f[0], size, offset})
	}
	if len(rows) < n {
		return invalid
	}
	slices.SortFunc(rows, func(a, b row) int { return a.offset - b.offset })
	set := map[string]bool{}
	for _, id := range want {
		set[id] = true
	}
	total := 0
	for _, v := range rows[:n] {
		total += v.size
		if !set[v.oid] || total > 512<<20 {
			return invalid
		}
		delete(set, v.oid)
	}
	return nil
}
