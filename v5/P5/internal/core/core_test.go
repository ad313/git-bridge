package core

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"golang.org/x/sys/windows"
)

func take[T any](v T, e error) func(*testing.T) T {
	return func(t *testing.T) T {
		t.Helper()
		if e != nil {
			t.Fatal(e)
		}
		return v
	}
}
func ok(t *testing.T, e error) {
	t.Helper()
	if e != nil {
		t.Fatal(e)
	}
}
func rejects(t *testing.T, e error, word string) {
	t.Helper()
	if e == nil || !strings.Contains(e.Error(), word) {
		t.Fatalf("expected %q, got %v", word, e)
	}
}
func equal(t *testing.T, a, b string) {
	t.Helper()
	if a != b {
		t.Fatalf("got %q want %q", a, b)
	}
}

func newDevice(t *testing.T, root, role string) *Core {
	t.Helper()
	c := take(Open(root))(t)
	t.Cleanup(func() {
		key := take(loadIdentity(c.state.Device, false))(t)
		c.Close()
		status, _, _ := deleteKey.Call(key.key, 0)
		if status != 0 {
			freeObject.Call(key.key)
			t.Errorf("test CNG key cleanup: %08x", status)
		}
	})
	ok(t, c.Initialize(role))
	return c
}

func git(t *testing.T, dir string, args ...string) string {
	t.Helper()
	cmd := exec.Command("git", args...)
	cmd.Dir = dir
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("git %v: %v %s", args, err, out)
	}
	return strings.TrimRight(string(out), "\r\n")
}
func makeFile(t *testing.T, dir, name, body string) {
	t.Helper()
	ok(t, os.WriteFile(filepath.Join(dir, name), []byte(body), 0600))
}
func readFile(t *testing.T, path string) []byte { t.Helper(); return take(os.ReadFile(path))(t) }
func fixture(t *testing.T, root, name string) (string, string) {
	t.Helper()
	work := filepath.Join(root, name+"-源代码")
	ok(t, os.Mkdir(work, 0700))
	git(t, work, "init", "-q", "--template=", "-b", "develop", "--object-format=sha1")
	git(t, work, "config", "user.name", "测试作者 "+name)
	git(t, work, "config", "user.email", "gb-test@example.invalid")
	makeFile(t, work, "首页.txt", "基础内容\n")
	makeFile(t, work, ".gitignore", "collision.txt\n")
	git(t, work, "add", ".")
	git(t, work, "commit", "-qm", name+" 根提交")
	git(t, work, "switch", "-qc", "review")
	makeFile(t, work, "collision.txt", "review tracked\n")
	git(t, work, "add", "-f", "collision.txt")
	git(t, work, "commit", "-qm", name+" 分支说明")
	git(t, work, "switch", "-q", "develop")
	bare := filepath.Join(root, name+"-裸库.git")
	git(t, root, "clone", "-q", "--bare", work, bare)
	return work, bare
}
func importOK(t *testing.T, c *Core, path, kind string) {
	t.Helper()
	view := take(c.InspectCard(path))(t)
	equal(t, view.Kind, kind)
	ok(t, c.ImportCard(path, view.Fingerprint, kind))
}
func bindOK(t *testing.T, c *Core, id, path string) BindPlan {
	t.Helper()
	plan := take(c.PrepareBind(context.Background(), id, path))(t)
	ok(t, c.ConfirmBind(context.Background(), plan.Token))
	return plan
}
func TestP2Acceptance(t *testing.T) {
	ctx := context.Background()
	root := t.TempDir()
	d := newDevice(t, filepath.Join(root, "v5-d"), "D")
	l := newDevice(t, filepath.Join(root, "v5-l"), "L")
	outsider := newDevice(t, filepath.Join(root, "v5-x"), "L")
	invites, replies, grants := filepath.Join(root, "invite.gbpair"), filepath.Join(root, "reply.gbpair"), filepath.Join(root, "grant.gbpair")
	ok(t, d.ExportCard(invites, "invite"))
	original := readFile(t, invites)
	rejects(t, d.ExportCard(invites, "invite"), "尚不存在")
	if !bytes.Equal(original, readFile(t, invites)) {
		t.Fatal("overwrote published original")
	}
	_, err := d.InspectCard(invites)
	rejects(t, err, "本设备")
	view := take(l.InspectCard(invites))(t)
	rejects(t, l.ImportCard(invites, strings.Repeat("0", 64), "invite"), "完整公钥指纹")
	equal(t, fingerprint(l.state.Peer), "")
	importOK(t, l, invites, "invite")
	importOK(t, outsider, invites, "invite")
	_, err = l.InspectCard(invites)
	rejects(t, err, "配对方向")
	ok(t, l.ExportCard(replies, "reply"))
	view = take(d.InspectCard(replies))(t)
	rejects(t, d.ImportCard(replies, strings.Repeat("A", 64), "reply"), "完整公钥指纹")
	equal(t, fingerprint(d.state.Peer), "")
	equal(t, view.Fingerprint, fingerprint(l.state.Public))
	importOK(t, d, replies, "reply")
	_, err = l.RepoStatus(ctx, "unknown")
	rejects(t, err, "项目未授权")
	_, err = l.Commits(ctx, "unknown", "develop", "", "", 0)
	rejects(t, err, "项目未授权")
	_, err = l.PrepareCheckout(ctx, "unknown", "develop")
	rejects(t, err, "项目未授权")
	_, err = Open(d.root)
	rejects(t, err, "独占")
	rejects(t, d.Initialize("L"), "角色已经固定")
	legacy := filepath.Join(root, "legacy")
	ok(t, os.Mkdir(legacy, 0700))
	makeFile(t, legacy, "settings.json", "{}")
	_, err = Open(legacy)
	rejects(t, err, "不能自动迁移")
	equal(t, string(readFile(t, filepath.Join(legacy, "settings.json"))), "{}")
	t.Logf("PASS T01 双端错误指纹、错方向、正确应答、配对未授权读写拒绝；固定角色、独占和旧根保护")

	work1, bare1 := fixture(t, root, "alpha")
	work2, bare2 := fixture(t, root, "beta")
	workWrong, _ := fixture(t, root, "unrelated")
	rejects(t, d.AddProject(ctx, "invalid", bare1, []string{"develop", "review"}, []Route{{"review", "develop"}}), "回交映射")
	ok(t, d.AddProject(ctx, "alpha", bare1, []string{"develop", "review"}, []Route{{"review", "review"}}))
	ok(t, d.AddProject(ctx, "beta", bare2, []string{"develop", "review"}, nil))
	rejects(t, d.AddProject(ctx, "duplicate", bare1, []string{"develop"}, nil), "目录已绑定")
	id1, id2 := d.state.Projects[0].Card.ID, d.state.Projects[1].Card.ID
	ok(t, d.ExportCard(grants, "grant"))
	_, err = outsider.InspectCard(grants)
	rejects(t, err, "收件设备")
	var signed envelope
	ok(t, json.Unmarshal(readFile(t, grants), &signed))
	signed.Signature[0] ^= 1
	tampered := filepath.Join(root, "tampered.gbpair")
	ok(t, os.WriteFile(tampered, take(json.Marshal(signed))(t), 0600))
	_, err = l.InspectCard(tampered)
	rejects(t, err, "签名无效")
	importOK(t, l, grants, "grant")
	beforeTrust := fingerprint(l.state.Peer)
	downgrade := filepath.Join(root, "downgrade.gbpair")
	peer := fingerprint(l.state.Public)
	p := d.state.Projects[0].Card
	p.Rule.Revision = 0
	ok(t, d.publish(downgrade, ".gbpair", Card{"GBPair1", d.state.Pair, "D", d.state.Public, &peer, []CardProject{p}}))
	_, err = l.InspectCard(downgrade)
	rejects(t, err, "回退")
	rewrite := filepath.Join(root, "rewrite.gbpair")
	p = d.state.Projects[0].Card
	p.Name = "changed"
	ok(t, d.publish(rewrite, ".gbpair", Card{"GBPair1", d.state.Pair, "D", d.state.Public, &peer, []CardProject{p, d.state.Projects[1].Card}}))
	_, err = l.InspectCard(rewrite)
	rejects(t, err, "已有项目授权不能改写")
	equal(t, fingerprint(l.state.Peer), beforeTrust)
	basis1, basis2 := filepath.Join(root, "1.gbbase"), filepath.Join(root, "2.gbbase")
	ok(t, d.ExportBasis(ctx, id1, basis1))
	ok(t, d.ExportBasis(ctx, id2, basis2))
	rejects(t, l.ImportBasis(id1, basis2), "不匹配")
	_, err = l.PrepareBind(ctx, id1, work1)
	rejects(t, err, "历史凭据")
	ok(t, l.ImportBasis(id1, basis1))
	ok(t, l.ImportBasis(id2, basis2))
	wrongHead := git(t, workWrong, "rev-parse", "HEAD")
	wrongIndex := readFile(t, filepath.Join(workWrong, ".git", "index"))
	_, err = l.PrepareBind(ctx, id1, workWrong)
	rejects(t, err, "无共同历史")
	equal(t, git(t, workWrong, "rev-parse", "HEAD"), wrongHead)
	if !bytes.Equal(wrongIndex, readFile(t, filepath.Join(workWrong, ".git", "index"))) {
		t.Fatal("mismatched repository modified")
	}
	git(t, work1, "remote", "add", "original", "https://example.invalid/test-only")
	for i := 0; i < 52; i++ {
		git(t, work1, "commit", "-q", "--allow-empty", "-m", fmt.Sprintf("本地独有 %02d", i))
	}
	originalHead := git(t, work1, "rev-parse", "HEAD")
	configPath := filepath.Join(work1, ".git", "config")
	originalConfig := readFile(t, configPath)
	bound := bindOK(t, l, id1, work1)
	if !strings.Contains(bound.LocalHistory, "52 条") {
		t.Fatal(bound.LocalHistory)
	}
	_, err = l.PrepareBind(ctx, id1, work1)
	rejects(t, err, "项目已绑定")
	empty := filepath.Join(root, "中文空目录")
	ok(t, os.Mkdir(empty, 0700))
	_, err = l.PrepareBind(ctx, id2, work1)
	rejects(t, err, "目录已绑定")
	canceled := take(l.PrepareBind(ctx, id2, work2))(t)
	l.DiscardPlans()
	rejects(t, l.ConfirmBind(ctx, canceled.Token), "失效")
	emptyBind := bindOK(t, l, id2, empty)
	if !emptyBind.Binding.Empty || len(take(os.ReadDir(empty))(t)) != 0 {
		t.Fatal("empty binding wrote files")
	}
	oldID := l.state.Projects[0].Card.ID
	ok(t, l.Rename(id1, " alpha-local "))
	equal(t, l.state.Projects[0].Card.ID, oldID)
	equal(t, l.state.Projects[0].Name, "alpha-local")
	if !bytes.Equal(originalConfig, readFile(t, configPath)) {
		t.Fatal("remote or Git config changed")
	}
	equal(t, git(t, work1, "rev-parse", "HEAD"), originalHead)
	ok(t, l.SetProjectActive(id1, false))
	_, err = l.Commits(ctx, id1, "develop", "", "", 0)
	rejects(t, err, "移除")
	equal(t, git(t, work1, "rev-parse", "HEAD"), originalHead)
	ok(t, l.SetProjectActive(id1, true))
	t.Logf("PASS T02 中文路径、既有与空目录、两项目、占用与重复绑定、相同 ID 改名、保留 52 个本地独有提交及远端配置；无关历史保留 HEAD/索引")

	for _, sample := range []struct{ id, path, author string }{{id1, bare1, "alpha"}, {id2, bare2, "beta"}, {id1, bare1, "alpha"}} {
		result := take(d.Commits(ctx, sample.id, "review", "", "", 0))(t)
		want := git(t, sample.path, "rev-parse", "refs/heads/review")
		equal(t, result.Rows[0].ID, want)
		equal(t, result.Rows[0].Author, git(t, sample.path, "log", "-1", "--format=%an", want))
		equal(t, result.Rows[0].Subject, git(t, sample.path, "log", "-1", "--format=%s", want))
		equal(t, result.Rows[0].Author, "测试作者 "+sample.author)
		detail := take(d.Detail(ctx, sample.id, "review", want))(t)
		if len(detail.Files) != 1 {
			t.Fatal(detail)
		}
		equal(t, detail.Files[0].Path, "collision.txt")
		equal(t, detail.Files[0].Status, "A")
		equal(t, detail.Files[0].Added, "1")
		t.Logf("Git 核对 %s review %s %s %s", sample.author, want, detail.Commit.Author, detail.Files[0].Path)
	}
	alphaReview := git(t, bare1, "rev-parse", "refs/heads/review")
	_, err = d.Detail(ctx, id2, "review", alphaReview)
	rejects(t, err, "当前授权分支")
	_, err = d.Commits(ctx, id1, "restricted", "", "", 0)
	rejects(t, err, "分支未授权")
	first := take(l.Commits(ctx, id1, "develop", "", "", 0))(t)
	second := take(l.Commits(ctx, id1, "develop", "", first.Tip, first.Next))(t)
	expected := strings.Fields(git(t, work1, "log", "--format=%H", "develop"))
	all := []string{}
	for _, row := range append(first.Rows, second.Rows...) {
		all = append(all, row.ID)
	}
	if len(first.Rows) != 50 || len(second.Rows) != 3 || !slices.Equal(expected, all) {
		t.Fatalf("pagination %d + %d", len(first.Rows), len(second.Rows))
	}
	for _, query := range []string{"测试作者", "本地独有 51", originalHead[:16], "不存在"} {
		result := take(l.Commits(ctx, id1, "develop", query, "", 0))(t)
		if (query == "不存在") != (len(result.Rows) == 0) {
			t.Fatalf("query %s %v", query, result)
		}
	}
	canceledCtx, cancel := context.WithCancel(ctx)
	cancel()
	_, err = repository(work1).run(canceledCtx, "status")
	rejects(t, err, "已取消")
	tinyCtx, tinyCancel := context.WithTimeout(ctx, time.Nanosecond)
	defer tinyCancel()
	time.Sleep(time.Millisecond)
	_, err = repository(work1).run(tinyCtx, "status")
	rejects(t, err, "超时")
	t.Logf("PASS T03 两项目切换、完整 ID/作者/说明/文件统计、分页 50+3、四种搜索和过期详情范围；Git 取消和超时")

	reviewRows := take(l.Commits(ctx, id1, "review", "", "", 0))(t)
	equal(t, reviewRows.Tip, alphaReview)
	equal(t, git(t, work1, "rev-parse", "HEAD"), originalHead)
	checkout := take(l.PrepareCheckout(ctx, id1, "review"))(t)
	makeFile(t, work1, "unexpected.txt", "untracked\n")
	indexPath := filepath.Join(work1, ".git", "index")
	index := readFile(t, indexPath)
	rejects(t, l.ConfirmCheckout(checkout.Token), "工作区或暂存区")
	equal(t, string(readFile(t, filepath.Join(work1, "unexpected.txt"))), "untracked\n")
	if !bytes.Equal(index, readFile(t, indexPath)) {
		t.Fatal("untracked failure altered index")
	}
	ok(t, os.Remove(filepath.Join(work1, "unexpected.txt")))
	checkout = take(l.PrepareCheckout(ctx, id1, "review"))(t)
	makeFile(t, work1, "collision.txt", "ignore collision\n")
	index = readFile(t, indexPath)
	rejects(t, l.ConfirmCheckout(checkout.Token), "碰撞")
	equal(t, string(readFile(t, filepath.Join(work1, "collision.txt"))), "ignore collision\n")
	equal(t, git(t, work1, "rev-parse", "HEAD"), originalHead)
	if !bytes.Equal(index, readFile(t, indexPath)) {
		t.Fatal("collision altered index")
	}
	ok(t, os.Remove(filepath.Join(work1, "collision.txt")))
	checkout = take(l.PrepareCheckout(ctx, id1, "review"))(t)
	makeFile(t, work1, "staged.txt", "valuable staged change\n")
	git(t, work1, "add", "staged.txt")
	index = readFile(t, indexPath)
	rejects(t, l.ConfirmCheckout(checkout.Token), "工作区或暂存区")
	if !bytes.Equal(index, readFile(t, indexPath)) {
		t.Fatal("staged change was altered")
	}
	equal(t, string(readFile(t, filepath.Join(work1, "staged.txt"))), "valuable staged change\n")
	git(t, work1, "restore", "--staged", "staged.txt")
	ok(t, os.Remove(filepath.Join(work1, "staged.txt")))
	checkout = take(l.PrepareCheckout(ctx, id1, "review"))(t)
	git(t, work1, "update-index", "--index-version=4")
	index = readFile(t, indexPath)
	rejects(t, l.ConfirmCheckout(checkout.Token), "索引或目标分支")
	if !bytes.Equal(index, readFile(t, indexPath)) {
		t.Fatal("changed index was rewritten")
	}
	git(t, work1, "switch", "--detach", "-q")
	_, err = l.PrepareCheckout(ctx, id1, "review")
	rejects(t, err, "分离 HEAD")
	git(t, work1, "switch", "-q", "develop")
	checkout = take(l.PrepareCheckout(ctx, id1, "review"))(t)
	git(t, work1, "update-ref", "refs/heads/review", originalHead, alphaReview)
	rejects(t, l.ConfirmCheckout(checkout.Token), "索引或目标分支")
	git(t, work1, "update-ref", "refs/heads/review", alphaReview, originalHead)
	checkout = take(l.PrepareCheckout(ctx, id1, "review"))(t)
	ok(t, l.ConfirmCheckout(checkout.Token))
	equal(t, git(t, work1, "rev-parse", "HEAD"), alphaReview)
	equal(t, git(t, work1, "branch", "--show-current"), "review")
	equal(t, git(t, work1, "rev-parse", "refs/heads/develop"), originalHead)
	rejects(t, l.ConfirmCheckout(checkout.Token), "失效")
	t.Logf("PASS T08 的 P2 写前保护：未跟踪/忽略碰撞、脏索引、干净但索引变更、分离 HEAD、目标端点变化均拒绝；检出 %s → %s", originalHead, alphaReview)

	// Crash after intent registration, before the external Git switch.
	pending := take(l.PrepareCheckout(ctx, id1, "develop"))(t)
	next := l.state
	next.Pending = &pending
	ok(t, l.save(next, "确认安全检出", id1, "待核实"))
	// Replace the instance using the same SQLite state and Windows CNG identity.
	handle := l.identity.key
	freeObject.Call(handle)
	l.identity = identity{}
	ok(t, l.db.Close())
	ok(t, windows.CloseHandle(l.lock))
	reopened := take(Open(l.root))(t)
	l.db, l.lock, l.identity, l.state = reopened.db, reopened.lock, reopened.identity, reopened.state
	equal(t, fingerprint(l.state.Peer), beforeTrust)
	equal(t, l.state.Projects[0].Name, "alpha-local")
	equal(t, take(l.RepoStatus(ctx, id1))(t).Branch, "review")
	if l.state.Pending != nil {
		t.Fatal("startup failed to reconcile unchanged checkout")
	}
	activities := take(l.Device())(t).Activity
	for _, a := range activities {
		line := a.Operation + " " + a.Project + " " + a.Result
		if strings.Contains(line, "https://") || strings.Contains(line, "BEGIN PRIVATE KEY") || strings.Contains(line, work1) {
			t.Fatal("sensitive fields in activity")
		}
	}
	t.Logf("PASS 重开 CNG/SQLite、同一授权与绑定、操作记录不含路径、远端地址及密钥，临时密钥随测试清理")
	if useBrowser() {
		captureBrowser(t, d, l, id1, id2, work1, invites)
	}
}
