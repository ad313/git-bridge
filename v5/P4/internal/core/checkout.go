package core

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"

	"github.com/google/uuid"
	"golang.org/x/sys/windows"
)

type Checkout struct {
	Token, Project, Identity, From, Before, To, After, Index string
	Rule                                                     int
}

func (repo repository) clean(ctx context.Context) (string, string, string, error) {
	meta := filepath.Join(string(repo), ".git")
	for _, name := range []string{"MERGE_HEAD", "REBASE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer", "BISECT_LOG", "index.lock", "AUTO_MERGE", "sharedindex"} {
		if _, err := os.Lstat(filepath.Join(meta, name)); !os.IsNotExist(err) {
			return "", "", "", errors.New("仓库存在进行中的 Git 操作或索引锁")
		}
	}
	branch, head, err := repo.head(ctx)
	if err != nil {
		return "", "", "", err
	}
	if !validBranch(branch) {
		return "", "", "", errors.New("分离 HEAD 或当前分支名不受支持，已阻止检出")
	}
	if _, err = localPath(filepath.Join(meta, "index")); err != nil {
		return "", "", "", err
	}
	before, err := indexDigest(string(repo))
	if err != nil {
		return "", "", "", err
	}
	work, err := repo.workingStatus(ctx)
	if err != nil {
		return "", "", "", err
	}
	if work != "工作区干净" {
		return "", "", "", errors.New(work + "，已阻止检出")
	}
	entries, err := repo.run(ctx, "ls-files", "-v", "-z")
	if err != nil {
		return "", "", "", err
	}
	for _, entry := range nullFields(entries) {
		if !strings.HasPrefix(entry, "H ") {
			return "", "", "", errors.New("索引存在跳过或未合并的项目，已阻止检出")
		}
	}
	after, err := indexDigest(string(repo))
	if err != nil {
		return "", "", "", err
	}
	if before != after {
		return "", "", "", errors.New("读取期间索引已变化，请重新检查")
	}
	return branch, head, after, nil
}

func (repo repository) tree(ctx context.Context, tip string) ([]string, error) {
	output, err := repo.run(ctx, "ls-tree", "-r", "-z", tip)
	if err != nil {
		return nil, err
	}
	paths := []string{}
	for _, line := range nullFields(output) {
		meta, path, ok := strings.Cut(line, "\t")
		if !ok || (!strings.HasPrefix(meta, "100644 blob ") && !strings.HasPrefix(meta, "100755 blob ")) {
			return nil, errors.New("检出前请移除或在外部处理符号链接与子模块")
		}
		paths = append(paths, path)
	}
	return paths, nil
}

func preflight(path string, before, after []string) error {
	tracked := map[string]bool{}
	seen := map[string]string{}
	for _, name := range before {
		tracked[name] = true
	}
	for _, name := range append(slices.Clone(before), after...) {
		parts := strings.Split(name, "/")
		current := path
		for i, part := range parts {
			lower := strings.ToLower(part)
			stem, _, _ := strings.Cut(lower, ".")
			if part == "" || part == "." || part == ".." || lower == ".git" || strings.ContainsAny(part, "<>:\"\\|?*\x00") || strings.IndexFunc(part, func(r rune) bool { return r < 32 || r == '�' }) >= 0 ||
				strings.HasSuffix(part, ".") || strings.HasSuffix(part, " ") || slices.Contains([]string{"con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9", "com¹", "com²", "com³", "lpt¹", "lpt²", "lpt³"}, stem) {
				return errors.New("目标树含 Windows 不支持的路径")
			}
			current = filepath.Join(current, part)
			key := strings.ToLower(current)
			if old, ok := seen[key]; ok && old != current {
				return errors.New("路径存在大小写冲突")
			}
			seen[key] = current
			flags, err := windows.GetFileAttributes(utf16(current))
			if err == windows.ERROR_FILE_NOT_FOUND || err == windows.ERROR_PATH_NOT_FOUND {
				continue
			}
			if err != nil || flags&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
				return fmt.Errorf("路径不可访问或是链接：%s", name)
			}
			directory := flags&windows.FILE_ATTRIBUTE_DIRECTORY != 0
			if i == len(parts)-1 {
				if directory || !tracked[name] || flags&windows.FILE_ATTRIBUTE_READONLY != 0 {
					return fmt.Errorf("忽略文件、未跟踪文件、只读文件或目录碰撞：%s", name)
				}
			} else if !directory {
				return fmt.Errorf("目录路径被占用：%s", name)
			}
		}
	}
	return nil
}

func (c *Core) checkout(ctx context.Context, id, target string) (Checkout, error) {
	result := Checkout{Project: id, To: target}
	p, _, err := c.project(id)
	if err != nil {
		return result, err
	}
	if c.state.Role != "L" {
		return result, errors.New("服务端裸库只支持浏览")
	}
	if c.state.Pending != nil {
		return result, errors.New("存在待核实的检出意图，请先在设备页核实")
	}
	repo, err := c.repository(ctx, p)
	if err != nil {
		return result, err
	}
	result.After, err = repo.branchTip(ctx, p, target)
	if err != nil {
		return result, err
	}
	result.From, result.Before, result.Index, err = repo.clean(ctx)
	if err != nil {
		return result, err
	}
	if result.From == target {
		return result, errors.New("目标分支已检出")
	}
	before, err := repo.tree(ctx, result.Before)
	if err != nil {
		return result, err
	}
	after, err := repo.tree(ctx, result.After)
	if err != nil {
		return result, err
	}
	if err = preflight(string(repo), before, after); err != nil {
		return result, err
	}
	result.Identity = p.Binding.Identity
	result.Rule = p.Card.Rule.Revision
	return result, nil
}

func (c *Core) PrepareCheckout(ctx context.Context, id, target string) (Checkout, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.plan = nil
	result, err := c.checkout(ctx, id, target)
	if err != nil {
		return result, err
	}
	result.Token = uuid.NewString()
	c.plan = &result
	return result, nil
}

func (c *Core) ConfirmCheckout(token string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	plan := c.plan
	c.plan = nil
	if plan == nil || token == "" || plan.Token != token {
		return errors.New("检出确认已失效，请重新检查")
	}
	ctx := context.Background()
	fresh, err := c.checkout(ctx, plan.Project, plan.To)
	if err != nil {
		return err
	}
	fresh.Token = token
	if fresh != *plan {
		return errors.New("HEAD、索引或目标分支已变化，原检出确认已失效")
	}
	next := c.state
	next.Pending = plan
	if err = c.save(next, "确认安全检出", plan.Project, "待核实"); err != nil {
		return err
	}
	p, _, _ := c.project(plan.Project)
	repo := repository(p.Binding.Path)
	_, switchErr := repo.run(ctx, "switch", "--no-guess", "--no-overwrite-ignore", "--", plan.To)
	if err = c.recoverCheckout(); err != nil {
		return err
	}
	if c.state.Pending != nil {
		return errors.New("无法确认检出结果。请核实工作区，应用不会自动重试或重置")
	}
	branch, head, err := repo.head(ctx)
	if err != nil || branch != plan.To || head != plan.After {
		if switchErr != nil {
			return errors.New("Git 拒绝了切换，已核对原 HEAD 和索引。请检查外部变动")
		}
		return errors.New("检出目标已变化，请刷新核对")
	}
	return nil
}

func (c *Core) recoverCheckout() error {
	plan := c.state.Pending
	if plan == nil {
		return nil
	}
	p, _, err := c.project(plan.Project)
	if err != nil {
		return nil
	}
	ctx := context.Background()
	repo, err := c.repository(ctx, p)
	if err != nil {
		return nil
	}
	branch, head, index, err := repo.clean(ctx)
	if err != nil {
		return nil
	}
	result := ""
	switch {
	case branch == plan.To && head == plan.After:
		result = "已核实目标分支"
	case branch == plan.From && head == plan.Before && index == plan.Index:
		result = "原 HEAD 和索引保持"
	default:
		return nil
	}
	next := c.state
	next.Pending = nil
	return c.save(next, "核实安全检出", plan.Project, result)
}

func (c *Core) ReconcileCheckout() error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if err := c.recoverCheckout(); err != nil {
		return err
	}
	if c.state.Pending != nil {
		return errors.New("仍无法确认原值或目标值，请用 Git 核对 HEAD、索引及工作树后再复核")
	}
	return nil
}
