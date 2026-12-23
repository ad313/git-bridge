package core

import (
	"context"
	"errors"
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"unicode/utf8"
)

type Revision struct {
	ID, Parents, Title, Branch, Author, Date string
	Files                                    int
}
type Object struct {
	Mode, ID string
	Size     int
}
type Entry struct {
	Project, Branch, Path, Status, Tip string
	Count                              int
	Left, Right                        Object
}
type Scope struct {
	Base, Tip    string
	Changes, Net int
	Files        []Entry
	Commits      []Revision
}
type Line struct {
	L, R          int
	Before, After string
	Changed       bool
}
type Page struct {
	Left, Right           Object
	Note                  string
	Total, Added, Deleted int
	Stops                 []int
	Rows                  []Line
}
type viewerCache struct {
	key     [5]string
	page    Page
	binding Binding
}

func (c *Core) authorizedTree(ctx context.Context, id, branch, tip string) (repository, error) {
	if !oidRule.MatchString(tip) {
		return "", errors.New("提交 ID 无效")
	}
	p, _, err := c.project(id)
	if err != nil {
		return "", err
	}
	if r := c.snapshotRepo(ctx, p, branch, tip); r != "" {
		return r, nil
	}
	r, err := c.repository(ctx, p)
	if err != nil {
		return "", err
	}
	head, err := r.branchTip(ctx, p, branch)
	if err != nil {
		return "", err
	}
	if head != tip {
		if _, err = r.run(ctx, "merge-base", "--is-ancestor", tip, head); err != nil {
			return "", errors.New("提交不在授权分支")
		}
	}
	return r, nil
}
func (c *Core) Scope(ctx context.Context, id, branch, base, tip string) (Scope, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	r, e := c.authorizedTree(ctx, id, branch, tip)
	if e != nil {
		return Scope{}, e
	}
	return r.scope(ctx, id, branch, base, tip)
}
func (r repository) endpoints(ctx context.Context, base, tip string) (string, error) {
	if base == "single" {
		parents, e := r.line(ctx, "show", "-s", "--format=%P", tip)
		if e != nil {
			return "", e
		}
		base, _, _ = strings.Cut(parents, " ")
		if base == "" {
			return "empty", nil
		}
	}
	if base == "empty" {
		return base, nil
	}
	if oidRule.MatchString(base) {
		if _, e := r.run(ctx, "merge-base", "--is-ancestor", base, tip); e == nil {
			return base, nil
		}
	}
	return "", errors.New("基准缺失或不是来源祖先，无法完整对比。请选择共同基线")
}
func (r repository) viewerTree(ctx context.Context, rev, path string) (map[string]Object, error) {
	out := map[string]Object{}
	if rev == "empty" {
		return out, nil
	}
	args := []string{"--literal-pathspecs", "ls-tree", "-rz", rev, "--"}
	if path != "" {
		args[2] = "-rzl"
		args = append(args, path)
	}
	raw, e := r.run(ctx, args...)
	if e != nil {
		return nil, e
	}
	for row := range strings.SplitSeq(raw, "\x00") {
		if row == "" {
			continue
		}
		meta, name, _ := strings.Cut(row, "\t")
		f := strings.Fields(meta)
		if len(f) < 3 || !utf8.ValidString(name) {
			return nil, errors.New("树路径编码异常")
		}
		size := -1
		if len(f) == 4 && f[3] != "-" {
			size, e = strconv.Atoi(f[3])
			if e != nil {
				return nil, e
			}
		}
		out[name] = Object{f[0], f[2], size}
	}
	return out, nil
}
func (r repository) scope(ctx context.Context, id, branch, base, tip string) (Scope, error) {
	s := Scope{Tip: tip, Files: []Entry{}, Commits: []Revision{}}
	start, e := r.endpoints(ctx, base, tip)
	if e != nil {
		return s, e
	}
	s.Base = start
	args := []string{"log", "--topo-order", "--root", "--diff-merges=first-parent", "--no-renames", "--raw", "-z", "--format=@%H %P%x00%an%x00%aI%x00%s", tip}
	if base == "single" {
		args = append(args, "-1")
	} else if start != "empty" {
		args = append(args, "^"+start)
	}
	raw, e := r.run(ctx, append(args, "--")...)
	if e != nil {
		return s, e
	}
	counts, last := map[string]int{}, map[string]string{}
	var commit string
	for raw != "" {
		if ctx.Err() != nil {
			return s, ctx.Err()
		}
		var token string
		token, raw, _ = strings.Cut(raw, "\x00")
		token = strings.TrimLeft(token, "\n")
		if token == "" {
			continue
		}
		field, rest, ok := strings.Cut(raw, "\x00")
		raw = rest
		if !ok || !utf8.ValidString(field) {
			return s, errors.New("提交或路径编码异常")
		}
		if token[0] == '@' {
			oid, parents, _ := strings.Cut(token[1:], " ")
			commit = oid
			date, rest, _ := strings.Cut(raw, "\x00")
			title, rest, ok := strings.Cut(rest, "\x00")
			if !ok || !utf8.ValidString(title) {
				return s, errors.New("提交编码异常")
			}
			raw = rest
			s.Commits = append(s.Commits, Revision{ID: oid, Parents: parents, Author: field, Date: date, Title: title, Branch: branch})
		} else if token[0] == ':' && commit != "" {
			if last[field] != commit {
				last[field] = commit
				counts[field]++
				s.Changes++
				s.Commits[len(s.Commits)-1].Files++
			}
		} else {
			return s, errors.New("Git 变更清单无效")
		}
	}
	a, e := r.viewerTree(ctx, start, "")
	if e != nil {
		return s, e
	}
	b, e := r.viewerTree(ctx, tip, "")
	if e != nil {
		return s, e
	}
	for path, n := range counts {
		l, h := a[path], b[path]
		status := "修改"
		switch {
		case l == h:
			status = "无净变化"
		case l.ID == "":
			status = "新增"
		case h.ID == "":
			status = "删除"
		case l.ID == h.ID:
			status = "模式变化"
		}
		if l != h {
			s.Net++
		}
		s.Files = append(s.Files, Entry{id, branch, path, status, tip, n, l, h})
	}
	slices.SortFunc(s.Files, func(a, b Entry) int { return strings.Compare(a.Path, b.Path) })
	return s, nil
}

func (c *Core) Lines(ctx context.Context, id, branch, base, tip, path string, offset int) (Page, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	project, _, e := c.project(id)
	if e != nil || project.Disabled || !slices.Contains(project.Card.Rule.Branches, branch) {
		return Page{}, errors.New("项目或分支不可用")
	}
	key := [5]string{id, branch, base, tip, path}
	if key != c.viewer.key || project.Binding != c.viewer.binding {
		r, e := c.authorizedTree(ctx, id, branch, tip)
		if e != nil {
			return Page{}, e
		}
		start, e := r.endpoints(ctx, base, tip)
		if e != nil {
			return Page{}, e
		}
		a, e := r.viewerTree(ctx, start, path)
		if e != nil {
			return Page{}, e
		}
		b, e := r.viewerTree(ctx, tip, path)
		if e != nil {
			return Page{}, e
		}
		p, e := r.compare(ctx, a[path], b[path])
		if e != nil {
			return Page{}, e
		}
		p.Total = len(p.Rows)
		c.viewer = viewerCache{key, p, project.Binding}
	}
	p := c.viewer.page
	if offset < 0 || offset > p.Total {
		return Page{}, errors.New("行位置无效")
	}
	p.Rows = p.Rows[offset:min(offset+256, p.Total)]
	return p, nil
}

var header = regexp.MustCompile("(?m)^@@ -([0-9]+)(,[0-9]+)? [+]([0-9]+)(,[0-9]+)? @@")

func number(s string) int {
	if s == "" {
		return 1
	}
	n, _ := strconv.Atoi(strings.TrimPrefix(s, ","))
	return n
}
func (r repository) compare(ctx context.Context, a, b Object) (Page, error) {
	p := Page{Left: a, Right: b, Stops: []int{}, Rows: []Line{}}
	for _, o := range []*Object{&p.Left, &p.Right} {
		if o.ID == "" {
			continue
		}
		if o.Mode == "160000" {
			p.Note = "子模块引用"
			continue
		}
		if o.Size < 0 {
			return p, errors.New("无法确定对象大小")
		}
		if o.Size > 4<<20 {
			p.Note = "超过 4 MiB，未加载文本"
		}
	}
	if a.ID == b.ID {
		switch {
		case a.ID == "":
			p.Note = "无净变化 · 两端均不存在"
		case a.Mode != b.Mode:
			p.Note = "仅模式变化"
		default:
			p.Note = "无净变化 · 两端对象相同"
		}
	}
	if p.Note != "" {
		return p, nil
	}
	var lines [2][]string
	for i, o := range []Object{a, b} {
		if o.ID == "" {
			continue
		}
		data, e := r.run(ctx, "cat-file", "blob", o.ID)
		if e != nil {
			return p, e
		}
		if strings.Contains(data, "\x00") {
			p.Note = "二进制文件"
			return p, nil
		}
		if !utf8.ValidString(data) {
			p.Note = "非 UTF-8 编码，未加载文本"
			return p, nil
		}
		if data != "" {
			if strings.Count(data, "\n") > 150000 {
				p.Note = "超过行数限制，未加载文本"
				return p, nil
			}
			lines[i] = strings.SplitAfter(data, "\n")
			if strings.HasSuffix(data, "\n") {
				lines[i] = lines[i][:len(lines[i])-1]
			}
		}
	}
	left, right := lines[0], lines[1]
	if len(left)+len(right) == 0 {
		p.Note = "空文件 · 0 字节"
		return p, nil
	}
	patch := fmt.Sprintf("@@ -%d,%d +%d,%d @@", min(1, len(left)), len(left), min(1, len(right)), len(right))
	if a.ID != "" && b.ID != "" {
		var e error
		patch, e = r.run(ctx, "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--text", "--no-indent-heuristic", "--diff-algorithm=myers", "--inter-hunk-context=0", "-U0", a.ID, b.ID)
		if e != nil {
			return p, e
		}
	}
	x, y := 0, 0
	emit := func(dl, dr int, change bool) error {
		if dl < 0 || dr < 0 || x+dl > len(left) || y+dr > len(right) {
			return errors.New("差异行范围异常")
		}
		for i := 0; i < max(dl, dr); i++ {
			if ctx.Err() != nil {
				return ctx.Err()
			}
			row := Line{Changed: change}
			if i < dl {
				row.Before = left[x]
				x++
				row.L = x
			}
			if i < dr {
				row.After = right[y]
				y++
				row.R = y
			}
			if !change && row.Before != row.After {
				return errors.New("差异对齐失败")
			}
			p.Rows = append(p.Rows, row)
		}
		return nil
	}
	for _, h := range header.FindAllStringSubmatch(patch, -1) {
		dl, dr := number(h[2]), number(h[4])
		start := number(h[1])
		if dl > 0 {
			start--
		}
		if e := emit(start-x, start-x, false); e != nil {
			return p, e
		}
		p.Stops = append(p.Stops, len(p.Rows))
		p.Added += dr
		p.Deleted += dl
		if e := emit(dl, dr, true); e != nil {
			return p, e
		}
	}
	if len(left)-x != len(right)-y {
		return p, errors.New("差异不完整")
	}
	err := emit(len(left)-x, len(right)-y, false)
	return p, err
}

// Combined pins the second authorized source at selection time. Only the
// requested source histories participate. Transport-only objects are absent.
func (c *Core) Combined(ctx context.Context, id, branch, base, tip, other string) (Scope, error) {
	s, e := c.Scope(ctx, id, branch, base, tip)
	if e != nil || other == "" || other == branch {
		return s, e
	}
	if base == "single" {
		return Scope{}, errors.New("单次提交不可跨分支")
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	p, _, e := c.project(id)
	if e != nil {
		return Scope{}, e
	}
	r, e := c.repository(ctx, p)
	if e != nil {
		return Scope{}, e
	}
	head, e := r.branchTip(ctx, p, other)
	if e != nil {
		return Scope{}, e
	}
	extra, e := r.scope(ctx, id, other, base, head)
	if e != nil {
		return Scope{}, e
	}
	s.Files = append(s.Files, extra.Files...)
	s.Changes += extra.Changes
	s.Net += extra.Net
	seen := make(map[string]bool)
	for _, rev := range s.Commits {
		seen[rev.ID] = true
	}
	for _, rev := range extra.Commits {
		if !seen[rev.ID] {
			s.Commits = append(s.Commits, rev)
		}
	}
	return s, nil
}
