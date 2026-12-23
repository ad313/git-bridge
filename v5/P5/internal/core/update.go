package core

import (
	"context"
	"errors"
	"github.com/google/uuid"
	"os"
	"path/filepath"
	"slices"
	"strings"
)

func (c *Core) findSnapshot(id string) (Snapshot, int, error) {
	for i, s := range c.state.Inbox {
		if s.ID == id && s.Result == "快照已保存" {
			return s, i, nil
		}
	}
	return Snapshot{}, 0, errors.New("快照不可更新或已被替代")
}
func (c *Core) check(ctx context.Context, id string) (u Update, err error) {
	s, _, e := c.findSnapshot(id)
	if e != nil {
		return u, e
	}
	p, _, e := c.project(s.Project)
	if e != nil || p.Disabled || p.Card.Rule.Revision != s.Revision || !slices.Contains(p.Card.Rule.Branches, s.Branch) || c.state.Pending != nil || c.state.Updating != nil || s.Generation < c.state.Exchange.Remote {
		return u, invalid
	}
	path := p.Binding.Path
	if e = space(path, s.Bytes*3); e != nil {
		return u, e
	}
	local, g, e := c.observe(ctx, p, s.Branch)
	if e != nil {
		return u, e
	}
	q := repository(s.Dir)
	r := repository(path)
	var before []string
	count := len(s.Remote.Commits)
	if p.Binding.Empty {
		if s.Branch != p.Card.Rule.Branches[0] {
			return u, errors.New("首次请先接收授权列表中的默认分支")
		}
	} else {
		b, h, _, e := r.clean(ctx)
		if e != nil {
			return u, e
		}
		if b != s.Branch || h != local {
			return u, errors.New("请先检出目标分支，不自动切换")
		}
		if _, e = q.endpoints(ctx, h, s.Tip); e != nil {
			return u, errors.New("本地已领先、分叉或无共同历史，保留快照")
		}
		sc, e := q.scope(ctx, s.Project, b, h, s.Tip)
		if e != nil {
			return u, e
		}
		count = len(sc.Commits)
		before, e = r.tree(ctx, h)
		if e != nil {
			return u, e
		}
	}
	after, e := q.tree(ctx, s.Tip)
	if e != nil {
		return u, e
	}
	if e = preflight(path, before, after); e != nil {
		return u, e
	}
	tree, e := q.line(ctx, "rev-parse", s.Tip+"^{tree}")
	if e != nil {
		return u, e
	}
	return Update{ID: id, Before: local, Tip: s.Tip, Branch: s.Branch, Tree: tree, Guard: g, Count: count}, nil
}
func (c *Core) CheckUpdate(ctx context.Context, id string) (Update, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.update = nil
	if c.state.Updating != nil {
		if err := c.reconcileUpdate(); err != nil {
			return Update{}, err
		}
	}
	u, e := c.check(ctx, id)
	if e != nil {
		return u, e
	}
	u.Token = uuid.NewString()
	c.update = &u
	return u, nil
}
func (c *Core) ApplyUpdate(token string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	ctx := context.Background()
	a := c.update
	c.update = nil
	if a == nil || a.Token != token {
		return invalid
	}
	u, e := c.check(ctx, a.ID)
	u.Token = token
	if e != nil {
		return e
	}
	if u != *a {
		return errors.New("工作区已变化，请重新检查")
	}
	s, _, _ := c.findSnapshot(a.ID)
	p, _, _ := c.project(s.Project)
	r := repository(p.Binding.Path)
	n := c.state
	n.Updating = a
	if e = c.save(n, "准备更新", s.Project, u.Before+" → "+u.Tip); e != nil {
		return e
	}
	defer func() {
		if c.state.Updating != nil {
			c.reconcileUpdate()
		}
	}()
	if p.Binding.Empty {
		if _, _, e = c.observe(ctx, p, s.Branch); e != nil {
			return e
		}
		if files, err := os.ReadDir(string(r)); err != nil {
			return err
		} else if len(files) != 0 && (p.Prepared == "" || !unborn(ctx, string(r), s.Branch, p.Prepared)) {
			return invalid
		} else if len(files) == 0 {
			if _, e = r.run(ctx, "init", "--template=", "--object-format=sha1", "-b", s.Branch); e != nil {
				return e
			}
		}
	}
	if _, e = r.run(ctx, "-c", "protocol.file.allow=always", "fetch", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", s.Dir, s.Tip); e != nil {
		return e
	}
	if p.Binding.Empty {
		files, e := os.ReadDir(string(r))
		if e != nil || len(files) != 1 || files[0].Name() != ".git" {
			return invalid
		}
		_, e = r.run(ctx, "checkout", "--no-overwrite-ignore", "-b", s.Branch, s.Tip)
		if e != nil {
			return e
		}
	} else {
		// Recheck after fetching objects, immediately before changing HEAD.
		c.state.Updating = nil
		v, err := c.check(ctx, a.ID)
		c.state.Updating = a
		v.Token = token
		if err != nil {
			return err
		}
		if v != u {
			return invalid
		}
		if _, e = r.run(ctx, "merge", "--ff-only", "--no-edit", "--no-overwrite-ignore", s.Tip); e != nil {
			return e
		}
	}
	return c.reconcileUpdate()
}
func (c *Core) reconcileUpdate() error {
	a := c.state.Updating
	s, i, e := c.findSnapshot(a.ID)
	if e != nil {
		return e
	}
	p, j, e := c.project(s.Project)
	if e != nil {
		return e
	}
	ctx := context.Background()
	path := p.Binding.Path
	r := repository(path)
	n := c.state
	n.Updating = nil
	if p.Binding.Empty {
		id, e := directoryID(path)
		if e != nil || id != p.Binding.Identity {
			return invalid
		}
		if files, e := os.ReadDir(path); e == nil && len(files) == 0 {
			return c.save(n, "更新未执行", s.Project, a.Tip)
		}
	} else if _, e = c.repository(ctx, p); e != nil {
		return e
	}
	binding, e := inspectRepo(ctx, path, false)
	if e == nil && p.Binding.Empty && unborn(ctx, path, s.Branch, binding.Identity) {
		n.Projects = slices.Clone(n.Projects)
		n.Projects[j].Prepared = binding.Identity
		return c.save(n, "已初始化，等待重新确认检出", s.Project, a.Tip)
	}
	if e != nil {
		return e
	}
	b, h, _, e := r.clean(ctx)
	if e != nil {
		return e
	}
	if h == a.Before && b == a.Branch && h != a.Tip {
		return c.save(n, "更新未执行", s.Project, a.Before)
	}
	tree, e := r.line(ctx, "write-tree")
	if e != nil || b != a.Branch || h != a.Tip || tree != a.Tree {
		return errors.New("更新结果待核实，保留现状与快照")
	}
	n.Projects = slices.Clone(n.Projects)
	n.Projects[j].Binding = binding
	n.Projects[j].Prepared = ""
	n.Inbox = slices.Clone(n.Inbox)
	n.Inbox[i].Result = "已更新"
	n.Inbox[i].Local = a.Before
	return c.save(n, "完成工作区更新", s.Project, a.Before+" → "+a.Tip+" · "+tree)
}
func (c *Core) resumeImport() {
	if c.state.Updating != nil {
		c.reconcileUpdate()
	}
	entries, _ := os.ReadDir(c.root)
	for _, f := range entries {
		if !f.IsDir() || !strings.HasPrefix(f.Name(), "incoming-") && !strings.HasPrefix(f.Name(), "snapshot-") {
			continue
		}
		path := filepath.Join(c.root, f.Name())
		if _, e := localPath(path); e != nil {
			continue
		}
		if !slices.ContainsFunc(c.state.Inbox, func(s Snapshot) bool { return s.Dir == path }) {
			if _, e := os.Stat(filepath.Join(path, ".gb-owned")); e == nil {
				os.RemoveAll(path)
			}
		}
	}
}

// Only resume an empty, unborn repository. Never reset an index or remove user files.
func unborn(ctx context.Context, path, branch, identity string) bool {
	b, e := inspectRepo(ctx, path, false)
	if e != nil || b.Identity != identity {
		return false
	}
	files, e := os.ReadDir(path)
	if e != nil || len(files) != 1 || files[0].Name() != ".git" {
		return false
	}
	for _, file := range []string{"index", "index.lock", "MERGE_HEAD", "rebase-apply", "rebase-merge", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer"} {
		if _, e = os.Lstat(filepath.Join(path, ".git", file)); !os.IsNotExist(e) {
			return false
		}
	}
	r := repository(path)
	head, e := r.line(ctx, "symbolic-ref", "HEAD")
	if e != nil || head != "refs/heads/"+branch {
		return false
	}
	refs, e := r.line(ctx, "for-each-ref", "--count=1")
	return e == nil && refs == ""
}
