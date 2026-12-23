package core

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf8"
)

type repository string

const maxGitOutput = 32 << 20

type boundedBuffer struct{ bytes.Buffer }

func (b *boundedBuffer) Write(p []byte) (int, error) {
	if b.Len()+len(p) > maxGitOutput {
		return 0, errors.New("Git 输出超过 32 MiB，请缩小查询范围")
	}
	return b.Buffer.Write(p)
}

func (repo repository) run(parent context.Context, args ...string) (string, error) {
	return repo.pipe(parent, nil, args...)
}
func (repo repository) pipe(parent context.Context, input io.Reader, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(parent, 30*time.Second)
	defer cancel()
	options := []string{"--no-pager", "--no-optional-locks", "--no-replace-objects", "-c", "core.hooksPath=NUL", "-c", "core.fsmonitor=false", "-c", "core.protectNTFS=true", "-c", "core.symlinks=false", "-c", "submodule.recurse=false", "-c", "protocol.allow=never", "-c", "maintenance.auto=false", "-c", "gc.auto=0", "-c", "i18n.logOutputEncoding=UTF-8"}
	cmd := exec.CommandContext(ctx, "git", append(options, args...)...)
	cmd.Stdin = input
	cmd.Dir = string(repo)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	for _, kv := range os.Environ() {
		name, _, _ := strings.Cut(kv, "=")
		if !strings.HasPrefix(strings.ToUpper(name), "GIT_") && !strings.EqualFold(name, "LC_ALL") && !strings.EqualFold(name, "LANG") {
			cmd.Env = append(cmd.Env, kv)
		}
	}
	cmd.Env = append(cmd.Env, "GIT_CONFIG_NOSYSTEM=1", "GIT_CONFIG_GLOBAL=NUL", "GIT_TERMINAL_PROMPT=0", "GIT_NO_LAZY_FETCH=1", "LC_ALL=C", "LANG=C")
	var output boundedBuffer
	cmd.Stdout = &output
	cmd.Stderr = io.Discard
	cmd.WaitDelay = 2 * time.Second
	err := cmd.Run()
	if ctx.Err() != nil {
		return "", errors.New("Git 查询已取消或超时")
	}
	if errors.Is(err, exec.ErrNotFound) || errors.Is(err, exec.ErrDot) {
		return "", errors.New("未找到 Git for Windows，请安装后重启")
	}
	if err != nil {
		var exit *exec.ExitError
		if errors.As(err, &exit) {
			if slices.Contains(args, "merge-tree") && exit.ExitCode() == 1 {
				return output.String(), err
			}
			return "", fmt.Errorf("Git %s 失败（退出代码 %d），请检查仓库状态", args[0], exit.ExitCode())
		}
		return "", fmt.Errorf("无法执行 Git %s 或输出超过限制", args[0])
	}
	return output.String(), nil
}
func (repo repository) line(ctx context.Context, args ...string) (string, error) {
	result, err := repo.run(ctx, args...)
	return strings.TrimRight(result, "\r\n"), err
}

func inspectRepo(ctx context.Context, path string, bare bool) (Binding, error) {
	path, err := localPath(path)
	if err != nil {
		return Binding{}, err
	}
	repo := repository(path)
	meta := path
	if !bare {
		meta = filepath.Join(path, ".git")
	}
	id, err := directoryID(meta)
	if err != nil {
		return Binding{}, errors.New("请选择独立 Git 仓库根目录。链接工作树及子目录不受支持")
	}
	objects := filepath.Join(meta, "objects")
	if _, err = localPath(objects); err != nil {
		return Binding{}, err
	}
	if _, err = directoryID(objects); err != nil {
		return Binding{}, errors.New("Git 对象目录无效")
	}
	if _, err = localPath(filepath.Join(meta, "config")); err != nil {
		return Binding{}, err
	}
	for _, name := range []string{"shallow", "commondir", "objects/info/alternates", "info/grafts", "info/sparse-checkout", "config.worktree", "objects/info/http-alternates"} {
		if _, err = os.Lstat(filepath.Join(meta, name)); !os.IsNotExist(err) {
			return Binding{}, errors.New("浅库、共享对象、稀疏仓库或独立工作树配置不受支持")
		}
	}
	// Read local key names before running a Git operation that honors repo configuration.
	keys, err := repo.run(ctx, "config", "--file", filepath.Join(meta, "config"), "--no-includes", "--null", "--name-only", "--list")
	if err != nil {
		return Binding{}, err
	}
	for _, key := range nullFields(keys) {
		lower := strings.ToLower(key)
		for _, prefix := range []string{"include.", "includeif.", "filter.", "extensions.", "core.worktree", "core.sparsecheckout", "core.fsmonitor", "core.hookspath", "core.splitindex", "core.untrackedcache", "core.attributesfile", "core.ignorestat", "core.preloadindex", "merge.", "diff.external", "url."} {
			if strings.HasPrefix(lower, prefix) {
				return Binding{}, errors.New("仓库含不支持的 Git 配置，请使用普通独立副本")
			}
		}
		if strings.HasSuffix(lower, ".promisor") || strings.HasSuffix(lower, ".partialclonefilter") || strings.HasSuffix(lower, ".mergeoptions") {
			return Binding{}, errors.New("部分克隆或自定义合并配置不受支持")
		}
	}
	actual, err := repo.line(ctx, "rev-parse", "--is-bare-repository", "--show-object-format")
	if err != nil {
		return Binding{}, err
	}
	if actual != strconv.FormatBool(bare)+"\nsha1" && actual != strconv.FormatBool(bare)+"\r\nsha1" {
		return Binding{}, errors.New("仓库类型不符，P2 仅支持普通 SHA-1 Git 仓库")
	}
	return Binding{Path: path, Identity: id}, nil
}

func nullFields(value string) []string {
	if value == "" {
		return nil
	}
	return strings.Split(strings.TrimSuffix(value, "\x00"), "\x00")
}

func (c *Core) repository(ctx context.Context, p Project) (repository, error) {
	if p.Disabled {
		return "", errors.New("项目已从本机工作区移除")
	}
	if p.Binding.Empty || p.Binding.Path == "" {
		return "", errors.New("项目未绑定可浏览的仓库，空目录等待后续首次检出")
	}
	current, err := inspectRepo(ctx, p.Binding.Path, c.state.Role == "D")
	if err != nil {
		return "", err
	}
	if current != p.Binding {
		return "", errors.New("仓库目录身份已变化，已停止操作")
	}
	return repository(current.Path), nil
}

func (repo repository) branchTip(ctx context.Context, p Project, branch string) (string, error) {
	if !validBranch(branch) || !slices.Contains(p.Card.Rule.Branches, branch) {
		return "", errors.New("分支未授权")
	}
	tip, err := repo.line(ctx, "rev-parse", "--verify", "refs/heads/"+branch+"^{commit}")
	if err != nil || !oidRule.MatchString(tip) {
		return "", errors.New("授权分支在本机不存在或不可读取")
	}
	return tip, nil
}

type RepoStatus struct {
	Branch, Head, State string
	Branches            []string
}

func (repo repository) head(ctx context.Context) (string, string, error) {
	output, err := repo.line(ctx, "rev-parse", "--verify", "HEAD^{commit}")
	if err != nil || !oidRule.MatchString(output) {
		return "", "", errors.New("无法核对当前 HEAD")
	}
	branch, _ := repo.line(ctx, "symbolic-ref", "--quiet", "--short", "HEAD")
	return branch, output, nil
}

func (repo repository) workingStatus(ctx context.Context) (string, error) {
	output, err := repo.run(ctx, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none")
	if err != nil {
		return "", err
	}
	if output != "" {
		return "工作区或暂存区有变化", nil
	}
	return "工作区干净", nil
}

func (c *Core) RepoStatus(ctx context.Context, id string) (RepoStatus, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	result := RepoStatus{Branches: []string{}}
	p, _, err := c.project(id)
	if err != nil {
		return result, err
	}
	if p.Disabled {
		return result, errors.New("项目已移除")
	}
	if p.Binding.Path == "" {
		result.State = "尚未绑定工作目录"
		return result, nil
	}
	if p.Binding.Empty {
		current, err := directoryID(p.Binding.Path)
		if err != nil || current != p.Binding.Identity {
			return result, errors.New("绑定的空目录身份已变化")
		}
		entries, err := os.ReadDir(p.Binding.Path)
		if err != nil || len(entries) != 0 {
			return result, errors.New("绑定时为空的目录已被外部改变")
		}
		result.State = "空目录已绑定，等待首次快照"
		return result, nil
	}
	repo, err := c.repository(ctx, p)
	if err != nil {
		return result, err
	}
	refs, err := repo.run(ctx, "for-each-ref", "--format=%(refname:strip=2)", "refs/heads/")
	if err != nil {
		return result, err
	}
	local := strings.Fields(refs)
	for _, branch := range p.Card.Rule.Branches {
		if slices.Contains(local, branch) {
			result.Branches = append(result.Branches, branch)
		}
	}
	if c.state.Role == "D" {
		result.State = "本地测试裸库"
		return result, nil
	}
	result.Branch, result.Head, err = repo.head(ctx)
	if err != nil {
		return result, err
	}
	result.State, err = repo.workingStatus(ctx)
	if result.Branch == "" {
		result.State = "分离 HEAD"
	}
	if c.state.Pending != nil && c.state.Pending.Project == id {
		result.State = "上次检出结果待人工核实"
	}
	return result, err
}

type Commit struct {
	ID, Author, Date, Subject string
	Parents                   []string
}
type CommitPage struct {
	Rows []Commit
	Tip  string
	Next int
}

const pageSize = 50

func (c *Core) Commits(ctx context.Context, id, branch, query, expected string, offset int) (CommitPage, error) {
	result := CommitPage{Rows: []Commit{}}
	if offset < 0 || offset > 1_000_000 || len(query) > 512 || (offset > 0 && !oidRule.MatchString(expected)) {
		return result, errors.New("搜索或分页参数无效")
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	p, _, err := c.project(id)
	if err != nil {
		return result, err
	}
	repo, err := c.repository(ctx, p)
	if err != nil {
		return result, err
	}
	result.Tip, err = repo.branchTip(ctx, p, branch)
	if err != nil {
		return result, err
	}
	if offset > 0 && expected != result.Tip {
		return result, errors.New("分支端点已变化，请刷新提交列表")
	}
	query = strings.ToLower(strings.TrimSpace(query))
	format := "--format=%H%x00%an%x00%aI%x00%s%x00%P"
	width := 5
	if query != "" {
		format += "%x00%B"
		width++
	}
	args := []string{"log", "-z", format}
	if query == "" {
		args = append(args, fmt.Sprintf("--max-count=%d", pageSize+1), fmt.Sprintf("--skip=%d", offset))
	}
	args = append(args, result.Tip, "--")
	output, err := repo.run(ctx, args...)
	if err != nil {
		return result, err
	}
	items := nullFields(output)
	if len(items)%width != 0 {
		return result, errors.New("Git 提交输出无法解码")
	}
	skipped := 0
	for i := 0; i < len(items); i += width {
		id, author, date, subject, parents := items[i], display(items[i+1]), items[i+2], display(items[i+3]), strings.Fields(items[i+4])
		if !oidRule.MatchString(id) {
			return result, errors.New("Git 返回的提交 ID 无效")
		}
		if query != "" && !strings.Contains(id, query) && !strings.Contains(strings.ToLower(author), query) && !strings.Contains(strings.ToLower(display(items[i+5])), query) {
			continue
		}
		if query != "" && skipped < offset {
			skipped++
			continue
		}
		if len(result.Rows) == pageSize {
			result.Next = offset + pageSize
			break
		}
		result.Rows = append(result.Rows, Commit{id, author, date, subject, parents})
	}
	return result, nil
}

type ChangedFile struct{ Status, Path, Added, Deleted string }
type Detail struct {
	Commit  Commit
	Message string
	Files   []ChangedFile
}

func display(value string) string { return strings.ToValidUTF8(value, "�") }

func (c *Core) Detail(ctx context.Context, id, branch, oid string) (Detail, error) {
	result := Detail{Files: []ChangedFile{}}
	if !oidRule.MatchString(oid) {
		return result, errors.New("提交 ID 无效")
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	p, _, err := c.project(id)
	if err != nil {
		return result, err
	}
	repo, err := c.repository(ctx, p)
	if err != nil {
		return result, err
	}
	tip, err := repo.branchTip(ctx, p, branch)
	if err != nil {
		return result, err
	}
	if _, err = repo.run(ctx, "merge-base", "--is-ancestor", oid, tip); err != nil {
		return result, errors.New("提交不在当前授权分支的历史中")
	}
	output, err := repo.run(ctx, "show", "-s", "--format=%H%x00%an%x00%aI%x00%s%x00%P%x00%B", oid, "--")
	if err != nil {
		return result, err
	}
	items := strings.SplitN(output, "\x00", 6)
	if len(items) != 6 || items[0] != oid {
		return result, errors.New("提交详情无法解码")
	}
	parents := strings.Fields(items[4])
	result.Commit = Commit{oid, display(items[1]), items[2], display(items[3]), parents}
	result.Message = strings.TrimRight(display(items[5]), "\r\n")
	ends := []string{oid}
	if len(parents) > 0 {
		ends = []string{parents[0], oid}
	}
	read := func(kind string) ([]string, error) {
		data, err := repo.run(ctx, append(append([]string{"diff-tree", "--root", "-r", "--no-commit-id", "--no-renames", "--no-ext-diff", "--no-textconv", "-z", kind}, ends...), "--")...)
		return nullFields(data), err
	}
	names, err := read("--name-status")
	if err != nil {
		return result, err
	}
	numbers, err := read("--numstat")
	if err != nil {
		return result, err
	}
	if len(names)%2 != 0 || len(names)/2 != len(numbers) {
		return result, errors.New("Git 文件状态与统计无法对应")
	}
	for i, number := range numbers {
		n := strings.SplitN(number, "\t", 3)
		if len(n) != 3 || n[2] != names[2*i+1] {
			return result, errors.New("Git 文件统计路径不匹配")
		}
		path := n[2]
		if !utf8.ValidString(path) {
			path = fmt.Sprintf("%s [%s]", display(path), hex.EncodeToString([]byte(path)))
		}
		result.Files = append(result.Files, ChangedFile{names[2*i], path, n[0], n[1]})
	}
	return result, nil
}

func indexDigest(path string) (string, error) {
	file, err := os.Open(filepath.Join(path, ".git", "index"))
	if err != nil {
		return "", errors.New("无法读取 Git 索引")
	}
	defer file.Close()
	h := sha256.New()
	if _, err = io.Copy(h, file); err != nil {
		return "", errors.New("无法核对 Git 索引")
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}
