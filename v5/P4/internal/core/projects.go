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
)

func containsPath(parent, child string) bool {
	parent = strings.ToLower(filepath.Clean(parent))
	child = strings.ToLower(filepath.Clean(child))
	return parent == child || strings.HasPrefix(child, strings.TrimRight(parent, "\\")+"\\")
}

func (c *Core) uniquePath(path, identity string) error {
	if containsPath(c.root, path) || containsPath(path, c.root) {
		return errors.New("项目目录与 V5 数据根重叠")
	}
	for _, p := range c.state.Projects {
		if p.Binding.Path != "" && (p.Binding.Identity == identity || containsPath(p.Binding.Path, path) || containsPath(path, p.Binding.Path)) {
			return errors.New("目录已绑定或与已绑定项目重叠")
		}
	}
	return nil
}

func (c *Core) uniqueName(name, id string) bool {
	for _, p := range c.state.Projects {
		if p.Card.ID != id && (strings.EqualFold(p.Name, name) || strings.EqualFold(p.Card.Name, name)) {
			return false
		}
	}
	return true
}

func (c *Core) AddProject(ctx context.Context, name, path string, branches []string, routes []Route) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.state.Role != "D" || c.identity.key == 0 {
		return errors.New("仅服务端可添加本地测试裸库")
	}
	if len(c.state.Projects) >= 64 {
		return errors.New("配对的项目数已达上限")
	}
	name = strings.TrimSpace(name)
	id := uuid.NewString()
	card := CardProject{Name: name, ID: id, Rule: Rule{Project: id, Revision: 1, Branches: slices.Clone(branches), Writes: slices.Clone(routes)}}
	if !validateProject(card) || !c.uniqueName(name, id) {
		return errors.New("请检查名称、重复项、允许分支及回交映射。main、master、develop 不可作为回交目标")
	}
	binding, err := inspectRepo(ctx, path, true)
	if err != nil {
		return err
	}
	if err = c.uniquePath(binding.Path, binding.Identity); err != nil {
		return err
	}
	p := Project{Card: card, Name: name, Binding: binding}
	for _, b := range branches {
		if _, err = repository(binding.Path).branchTip(ctx, p, b); err != nil {
			return fmt.Errorf("允许分支 %s 在裸库中不存在", b)
		}
	}
	next := c.state
	next.Projects = append(append([]Project{}, next.Projects...), p)
	return c.save(next, "添加测试裸库", id, "完成")
}

func (c *Core) Rename(id, name string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	p, index, err := c.project(id)
	if err != nil {
		return err
	}
	name = strings.TrimSpace(name)
	if p.Disabled || !validName(name) || !c.uniqueName(name, id) {
		return errors.New("名称须为 1–20 个允许字符、不可重复，项目须可用")
	}
	p.Name = name
	return c.replace(index, p, "修改本机显示名称")
}

func (c *Core) SetProjectActive(id string, active bool) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	p, index, err := c.project(id)
	if err != nil {
		return err
	}
	if c.state.Pending != nil && c.state.Pending.Project == id {
		return errors.New("请先核实上一次检出")
	}
	p.Disabled = !active
	c.plan = nil
	c.bindPlan = nil
	if active {
		return c.replace(index, p, "恢复本机项目")
	}
	return c.replace(index, p, "移除本机项目")
}

type BindPlan struct {
	Token, Project, Branch, Head, LocalHistory string
	Binding                                    Binding
}

func (c *Core) binding(ctx context.Context, id, path string) (BindPlan, error) {
	result := BindPlan{Project: id}
	p, _, err := c.project(id)
	if err != nil {
		return result, err
	}
	if c.state.Role != "L" || len(c.state.Peer) == 0 || p.Disabled {
		return result, errors.New("客户端项目尚未授权或已移除")
	}
	if p.Binding.Path != "" {
		return result, errors.New("项目已绑定。变更上游必须使用新项目 ID")
	}
	path, err = localPath(path)
	if err != nil {
		return result, err
	}
	identity, err := directoryID(path)
	if err != nil {
		return result, errors.New("请选择已存在的本机空目录或仓库根目录")
	}
	entries, err := os.ReadDir(path)
	if err != nil {
		return result, errors.New("无法读取工作目录")
	}
	if len(entries) == 0 {
		result.Binding = Binding{Path: path, Identity: identity, Empty: true}
		result.LocalHistory = "空目录。等待后续快照首次检出。"
		if err = c.uniquePath(path, result.Binding.Identity); err != nil {
			return result, err
		}
	} else {
		result.Binding, err = inspectRepo(ctx, path, false)
		if err != nil {
			return result, errors.New("目录非空，且不是受支持的独立 Git 仓库")
		}
		if err = c.uniquePath(path, result.Binding.Identity); err != nil {
			return result, err
		}
		repo := repository(path)
		result.Branch, result.Head, err = repo.head(ctx)
		if err != nil {
			return result, err
		}
		if !slices.Contains(p.Card.Rule.Branches, result.Branch) {
			return result, errors.New("当前分支不在项目授权范围内")
		}
		signedRoots := p.Roots[result.Branch]
		if len(signedRoots) == 0 {
			return result, errors.New("已有仓库需要先导入服务端签发的 .gbbase 历史凭据")
		}
		roots, err := repo.run(ctx, "rev-list", "--max-parents=0", result.Head, "--")
		if err != nil {
			return result, err
		}
		common := false
		for _, root := range strings.Fields(roots) {
			if slices.Contains(signedRoots, root) {
				common = true
				break
			}
		}
		if !common {
			return result, errors.New("无共同历史，目录、远端、HEAD 和索引均未修改")
		}
		result.LocalHistory = "已核对共同根提交。保留全部本地提交及远端配置。"
		if tip := p.Tips[result.Branch]; tip != "" {
			if _, e := repo.run(ctx, "cat-file", "-e", tip+"^{commit}"); e == nil {
				if count, e := repo.line(ctx, "rev-list", "--count", tip+".."+result.Head, "--"); e == nil {
					result.LocalHistory = "相对凭据记录的上游端点，本地独有提交 " + count + " 条。保留全部提交及远端配置。"
				}
			} else {
				result.LocalHistory += " 本机缺少上游端点对象，暂无法统计独有提交数。"
			}
		}
	}
	return result, nil
}

func (c *Core) PrepareBind(ctx context.Context, id, path string) (BindPlan, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.bindPlan = nil
	result, err := c.binding(ctx, id, path)
	if err != nil {
		return result, err
	}
	result.Token = uuid.NewString()
	c.bindPlan = &result
	return result, nil
}

func (c *Core) ConfirmBind(ctx context.Context, token string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	plan := c.bindPlan
	c.bindPlan = nil
	if plan == nil || token == "" || plan.Token != token {
		return errors.New("绑定确认已失效，请重新检查")
	}
	fresh, err := c.binding(ctx, plan.Project, plan.Binding.Path)
	if err != nil {
		return err
	}
	fresh.Token = token
	if fresh != *plan {
		return errors.New("目录、HEAD 或授权凭据已变化，请重新检查绑定")
	}
	p, index, err := c.project(plan.Project)
	if err != nil {
		return err
	}
	p.Binding = fresh.Binding
	return c.replace(index, p, "绑定客户端工作目录")
}

func (c *Core) DiscardPlans() {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.plan = nil
	c.bindPlan = nil
	c.cardPlan = nil
}
