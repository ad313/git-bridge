package core

import (
	"bytes"
	"context"
	"crypto"
	"crypto/rsa"
	"crypto/sha256"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"reflect"
	"regexp"
	"slices"
	"strings"

	"golang.org/x/sys/windows"
)

const cardMax = 1 << 20

type Route struct{ Source, Target string }
type Rule struct {
	Project   string
	Revision  int
	Branches  []string
	Writes    []Route
	Protected []string
}
type CardProject struct {
	Name string
	Rule Rule
	ID   string `json:"Id"`
}
type Card struct {
	Version, Pair, Role string
	Key                 []byte
	Recipient           *string
	Projects            []CardProject
}
type Basis struct {
	Version, Pair, Recipient, Project string
	Revision                          int
	Roots                             map[string][]string
	Tips                              map[string]string
}
type envelope struct{ Data, Signature []byte }
type CardView struct {
	Kind, Fingerprint string
	Projects          []CardProject
}

var nameRule = regexp.MustCompile("^[A-Za-z0-9._-]{1,20}$")
var branchRule = regexp.MustCompile("^[A-Za-z0-9_-][A-Za-z0-9._/-]{0,150}$")
var oidRule = regexp.MustCompile("^[a-f0-9]{40}$")

func validName(name string) bool { return name != "." && name != ".." && nameRule.MatchString(name) }
func validBranch(name string) bool {
	if !branchRule.MatchString(name) || strings.Contains(name, "..") {
		return false
	}
	for _, part := range strings.Split(name, "/") {
		if part == "" || strings.HasPrefix(part, ".") || strings.HasSuffix(part, ".") || strings.HasSuffix(strings.ToLower(part), ".lock") {
			return false
		}
	}
	return true
}
func fingerprint(data []byte) string {
	if len(data) == 0 {
		return ""
	}
	sum := sha256.Sum256(data)
	return strings.ToUpper(hex.EncodeToString(sum[:]))
}
func validateProject(p CardProject) bool {
	rule := p.Rule
	if !validName(p.Name) || !validID(p.ID) || p.ID != rule.Project || rule.Revision != 1 || len(rule.Branches) == 0 || len(rule.Branches) > 128 {
		return false
	}
	branches := map[string]bool{}
	for _, b := range rule.Branches {
		lower := strings.ToLower(b)
		if !validBranch(b) || branches[lower] {
			return false
		}
		branches[lower] = true
	}
	for _, b := range rule.Protected {
		if !validBranch(b) {
			return false
		}
	}
	routes := map[Route]bool{}
	for _, r := range rule.Writes {
		if routes[r] || !slices.Contains(rule.Branches, r.Source) || !slices.Contains(rule.Branches, r.Target) {
			return false
		}
		for _, b := range append([]string{"main", "master", "develop"}, rule.Protected...) {
			if strings.EqualFold(r.Target, b) {
				return false
			}
		}
		routes[r] = true
	}
	return true
}

func decode(data []byte, target any) error {
	// Match duplicate property names case-insensitively, as encoding/json does.
	scan := json.NewDecoder(bytes.NewReader(data))
	var check func(int) error
	check = func(depth int) error {
		if depth > 16 {
			return errors.New("签名文件层级超限")
		}
		token, err := scan.Token()
		if err != nil {
			return err
		}
		switch token {
		case json.Delim('{'):
			keys := map[string]bool{}
			for scan.More() {
				key, err := scan.Token()
				if err != nil {
					return err
				}
				lower := strings.ToLower(key.(string))
				if keys[lower] {
					return errors.New("签名文件存在重复字段")
				}
				keys[lower] = true
				if err = check(depth + 1); err != nil {
					return err
				}
			}
		case json.Delim('['):
			for scan.More() {
				if err = check(depth + 1); err != nil {
					return err
				}
			}
		default:
			return nil
		}
		_, err = scan.Token()
		return err
	}
	if err := check(0); err != nil {
		return err
	}
	if _, err := scan.Token(); err != io.EOF {
		return errors.New("签名文件包含多余内容")
	}
	parser := json.NewDecoder(bytes.NewReader(data))
	parser.DisallowUnknownFields()
	return parser.Decode(target)
}

func readSigned(path string) (envelope, error) {
	var signed envelope
	local, err := localPath(path)
	if err != nil {
		return signed, err
	}
	info, err := os.Stat(local)
	if err != nil || !info.Mode().IsRegular() || info.Size() > cardMax {
		return signed, errors.New("签名文件不可读取或超过 1 MiB")
	}
	file, err := os.Open(local)
	if err != nil {
		return signed, errors.New("无法读取签名文件")
	}
	defer file.Close()
	data, err := io.ReadAll(io.LimitReader(file, cardMax+1))
	if err != nil || len(data) > cardMax || decode(data, &signed) != nil || len(signed.Signature) != 256 || len(signed.Data) == 0 {
		return signed, errors.New("签名文件格式无效")
	}
	return signed, nil
}

func verify(data envelope, key []byte) error {
	parsed, err := x509.ParsePKIXPublicKey(key)
	public, ok := parsed.(*rsa.PublicKey)
	if err != nil || !ok || public.N.BitLen() != 2048 {
		return errors.New("对端公钥格式不受支持")
	}
	raw, err := x509.MarshalPKIXPublicKey(public)
	if err != nil || !bytes.Equal(raw, key) {
		return errors.New("对端公钥不是标准 SPKI")
	}
	digest := sha256.Sum256(data.Data)
	return rsa.VerifyPSS(public, crypto.SHA256, digest[:], data.Signature, &rsa.PSSOptions{SaltLength: rsa.PSSSaltLengthEqualsHash})
}

func (c *Core) publish(path, extension string, value any) error {
	if !strings.EqualFold(filepath.Ext(path), extension) {
		return fmt.Errorf("请保存为 %s 文件", extension)
	}
	local, err := localPath(path)
	if err != nil {
		return err
	}
	data, err := json.Marshal(value)
	if err != nil {
		return errors.New("无法编码签名文件")
	}
	sig, err := c.identity.sign(data)
	if err != nil {
		return err
	}
	signed := envelope{data, sig}
	encoded, err := json.Marshal(signed)
	if err != nil || len(encoded) > cardMax || verify(signed, c.identity.public) != nil {
		return errors.New("签名文件超过上限或本机自验失败")
	}
	temp, err := os.CreateTemp(filepath.Dir(local), ".gitbridge-p2-")
	if err != nil {
		return errors.New("无法在目标目录保存签名文件")
	}
	defer os.Remove(temp.Name())
	_, writeErr := temp.Write(encoded)
	syncErr := temp.Sync()
	closeErr := temp.Close()
	if errors.Join(writeErr, syncErr, closeErr) != nil {
		return errors.New("签名文件写入失败")
	}
	if err = windows.MoveFileEx(utf16(temp.Name()), utf16(local), windows.MOVEFILE_WRITE_THROUGH); err != nil {
		return errors.New("无法发布签名文件。请选择尚不存在的文件名")
	}
	return nil
}

func (c *Core) ExportCard(path, kind string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.identity.key == 0 {
		return errors.New("请先初始化本机角色")
	}
	s := c.state
	card := Card{Version: "GBPair1", Pair: s.Pair, Role: s.Role, Key: s.Public, Projects: []CardProject{}}
	switch {
	case kind == "invite" && s.Role == "D" && len(s.Peer) == 0:
	case kind == "reply" && s.Role == "L" && len(s.Peer) > 0:
		peer := fingerprint(s.Peer)
		card.Recipient = &peer
	case kind == "grant" && s.Role == "D" && len(s.Peer) > 0 && len(s.Projects) > 0:
		peer := fingerprint(s.Peer)
		card.Recipient = &peer
		for _, p := range s.Projects {
			card.Projects = append(card.Projects, p.Card)
		}
	default:
		return errors.New("当前角色、配对状态或项目不足以导出此类文件")
	}
	if err := c.publish(path, ".gbpair", card); err != nil {
		return err
	}
	// A published card can be recovered from the selected destination.
	if err := c.save(s, "导出 "+cardLabel(kind), "", "完成"); err != nil {
		return errors.New("文件已生成，操作记录未能确认。请核对所选目标")
	}
	return nil
}

func cardLabel(kind string) string {
	switch kind {
	case "invite":
		return "配对邀请"
	case "reply":
		return "配对应答"
	default:
		return "项目授权"
	}
}

func (c *Core) inspectCard(path string) (Card, CardView, error) {
	var card Card
	var view CardView
	if c.identity.key == 0 {
		return card, view, errors.New("请先初始化本机角色")
	}
	signed, err := readSigned(path)
	if err != nil {
		return card, view, err
	}
	if decode(signed.Data, &card) != nil || card.Version != "GBPair1" || !validID(card.Pair) || card.Projects == nil || len(card.Projects) > 64 || verify(signed, card.Key) != nil {
		return card, view, errors.New("GBPair1 格式、版本或签名无效")
	}
	s := c.state
	view.Fingerprint = fingerprint(card.Key)
	view.Projects = []CardProject{}
	if view.Fingerprint == fingerprint(s.Public) || (len(s.Peer) > 0 && !bytes.Equal(s.Peer, card.Key)) {
		return card, view, errors.New("文件来自本设备或未经信任的对端，已保留原信任")
	}
	addressed := card.Recipient != nil && *card.Recipient == fingerprint(s.Public) && card.Pair == s.Pair
	switch {
	case s.Role == "L" && card.Role == "D" && card.Recipient == nil && len(s.Peer) == 0:
		// V4 can include projects in an unaddressed invitation. Only an addressed grant authorizes them.
		view.Kind = "invite"
	case s.Role == "D" && card.Role == "L" && addressed && len(card.Projects) == 0:
		view.Kind = "reply"
	case s.Role == "L" && card.Role == "D" && addressed && len(s.Peer) > 0:
		view.Kind = "grant"
		seen := map[string]bool{}
		names := map[string]bool{}
		if len(card.Projects) == 0 || len(card.Projects) < len(s.Projects) {
			return card, view, errors.New("项目授权为空或试图回退已有规则")
		}
		for i, project := range card.Projects {
			name := strings.ToLower(project.Name)
			if !validateProject(project) || seen[project.ID] || names[name] {
				return card, view, errors.New("项目授权、分支或回交映射无效")
			}
			seen[project.ID] = true
			names[name] = true
			if i < len(s.Projects) && !reflect.DeepEqual(project, s.Projects[i].Card) {
				return card, view, errors.New("已有项目授权不能改写、重排或降级")
			}
			if i >= len(s.Projects) {
				for _, existing := range s.Projects {
					if strings.EqualFold(existing.Name, project.Name) {
						return card, view, errors.New("新授权名称与本机显示名称重复，请先调整本机名称")
					}
				}
			}
		}
		view.Projects = card.Projects
	default:
		return card, view, errors.New("配对方向、收件设备或配对编号不符")
	}
	return card, view, nil
}

func (c *Core) InspectCard(path string) (CardView, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.cardPlan = nil
	card, view, err := c.inspectCard(path)
	if err == nil {
		c.cardPlan = &card
	}
	return view, err
}

func (c *Core) ImportCard(path, verified, expectedKind string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	card, view, err := c.inspectCard(path)
	if err != nil {
		return err
	}
	if view.Kind != expectedKind || strings.TrimSpace(verified) != view.Fingerprint {
		return errors.New("类型或完整公钥指纹不一致，未建立或变更信任")
	}
	if c.cardPlan == nil || !reflect.DeepEqual(*c.cardPlan, card) {
		return errors.New("配对文件已变化，请重新选择和检查")
	}
	next := c.state
	next.Peer = card.Key
	next.Pair = card.Pair
	if view.Kind == "grant" {
		next.Projects = append([]Project{}, next.Projects...)
		for _, p := range card.Projects[len(next.Projects):] {
			next.Projects = append(next.Projects, Project{Card: p, Name: p.Name})
		}
	}
	c.plan = nil
	c.bindPlan = nil
	c.cardPlan = nil
	return c.save(next, "导入 "+cardLabel(view.Kind), "", "完成")
}

func (c *Core) ExportBasis(ctx context.Context, id, path string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	p, _, err := c.project(id)
	if err != nil {
		return err
	}
	if c.state.Role != "D" || len(c.state.Peer) == 0 || p.Disabled {
		return errors.New("只有已配对服务端的有效项目可以签发历史凭据")
	}
	repo, err := c.repository(ctx, p)
	if err != nil {
		return err
	}
	proof := Basis{Version: "GBV5Bind1", Pair: c.state.Pair, Recipient: fingerprint(c.state.Peer), Project: id, Revision: p.Card.Rule.Revision, Roots: map[string][]string{}, Tips: map[string]string{}}
	for _, b := range p.Card.Rule.Branches {
		tip, err := repo.branchTip(ctx, p, b)
		if err != nil {
			return err
		}
		proof.Tips[b] = tip
		result, err := repo.run(ctx, "rev-list", "--max-parents=0", tip, "--")
		if err != nil {
			return fmt.Errorf("无法读取授权分支 %s 的根提交", b)
		}
		proof.Roots[b] = strings.Fields(result)
	}
	if err = c.publish(path, ".gbbase", proof); err != nil {
		return err
	}
	if err = c.save(c.state, "导出绑定历史凭据", id, "完成"); err != nil {
		return errors.New("历史凭据已生成，操作记录未能确认")
	}
	return nil
}

func (c *Core) ImportBasis(id, path string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	p, index, err := c.project(id)
	if err != nil {
		return err
	}
	if c.state.Role != "L" || len(c.state.Peer) == 0 || p.Disabled {
		return errors.New("只有已获授权的客户端项目可以导入历史凭据")
	}
	signed, err := readSigned(path)
	if err != nil {
		return err
	}
	var proof Basis
	if verify(signed, c.state.Peer) != nil || decode(signed.Data, &proof) != nil || proof.Version != "GBV5Bind1" || proof.Pair != c.state.Pair || proof.Recipient != fingerprint(c.state.Public) || proof.Project != p.Card.ID || proof.Revision != p.Card.Rule.Revision {
		return errors.New("历史凭据与已信任服务端、当前项目或规则版本不匹配")
	}
	if len(proof.Roots) != len(p.Card.Rule.Branches) || len(proof.Tips) != len(p.Card.Rule.Branches) {
		return errors.New("历史凭据未覆盖授权分支")
	}
	for _, branch := range p.Card.Rule.Branches {
		roots := proof.Roots[branch]
		if len(roots) == 0 || len(roots) > 512 || !oidRule.MatchString(proof.Tips[branch]) {
			return errors.New("历史凭据根提交范围无效")
		}
		for _, root := range roots {
			if !oidRule.MatchString(root) {
				return errors.New("历史凭据对象 ID 无效")
			}
		}
	}
	p.Roots = proof.Roots
	p.Tips = proof.Tips
	c.plan = nil
	c.bindPlan = nil
	return c.replace(index, p, "导入绑定历史凭据")
}
