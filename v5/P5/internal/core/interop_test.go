package core

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func runPeer(dir string, args ...string) (string, error) {
	cmd := exec.Command("dotnet", args...)
	cmd.Dir = dir
	out, err := cmd.CombinedOutput()
	return strings.TrimSpace(string(out)), err
}
func TestV4Interop(t *testing.T) {
	if os.Getenv("GITBRIDGE_P2_V4") != "1" {
		t.Skip("set GITBRIDGE_P2_V4=1 to run the V4 .NET 10 test peer")
	}
	ctx := context.Background()
	root := t.TempDir()
	build := filepath.Join(root, "peer")
	ok(t, os.Mkdir(build, 0700))
	v4 := take(filepath.Abs("../../../.."))(t)
	v4 = filepath.Join(v4, "v4")
	helper := take(filepath.Abs("../../tests/V4Peer.cs"))(t)
	sources := []string{filepath.Join(v4, "Desktop", "Session.cs"), helper}
	paths := take(filepath.Glob(filepath.Join(v4, "src", "*.cs")))(t)
	sources = append(sources, paths...)
	for _, path := range sources {
		makeFile(t, build, filepath.Base(path), string(readFile(t, path)))
	}
	makeFile(t, build, "Peer.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>")
	output, err := runPeer(build, "build", "--nologo", "-c", "Release")
	if err != nil {
		t.Fatalf("V4 test peer build: %s", output)
	}
	dll := filepath.Join(build, "bin", "Release", "net10.0-windows", "Peer.dll")
	peer := func(role string, args ...string) string {
		directory := filepath.Join(root, "v4-"+role)
		result, err := runPeer(build, append([]string{dll, directory, role}, args...)...)
		if err != nil {
			t.Fatalf("V4 peer %s %s: %s", role, args[0], result)
		}
		return result
	}
	for _, role := range []string{"D", "L"} {
		t.Cleanup(func() {
			directory := filepath.Join(root, "v4-"+role)
			if _, err := os.Stat(filepath.Join(directory, "settings.json")); err == nil {
				output, err := runPeer(build, dll, directory, role, "cleanup")
				if err != nil {
					t.Errorf("V4 test CNG cleanup: %v %s", err, output)
				}
			}
		})
	}
	relay := filepath.Join(root, "relay")
	ok(t, os.Mkdir(relay, 0700))
	_, bare := fixture(t, root, "compatible")
	d := newDevice(t, filepath.Join(root, "v5-D"), "D")
	l := newDevice(t, filepath.Join(root, "v5-L"), "L")

	// V5 server -> V4 client: invitation and grant from Go/CNG, reply from the actual V4 Session.
	v4LPrint := peer("L", "fingerprint")
	invite := filepath.Join(relay, "v5-invite.gbpair")
	ok(t, d.ExportCard(invite, "invite"))
	equal(t, peer("L", "import", invite, fingerprint(d.state.Public)), "[]")
	reply := peer("L", "export", relay)
	equal(t, take(d.InspectCard(reply))(t).Fingerprint, v4LPrint)
	importOK(t, d, reply, "reply")
	ok(t, d.AddProject(ctx, "compatible", bare, []string{"develop", "review"}, []Route{{"review", "review"}}))
	grant := filepath.Join(relay, "v5-grant.gbpair")
	ok(t, d.ExportCard(grant, "grant"))
	var actual []CardProject
	ok(t, json.Unmarshal([]byte(peer("L", "import", grant, fingerprint(d.state.Public))), &actual))
	if len(actual) != 1 || actual[0].ID != d.state.Projects[0].Card.ID || len(actual[0].Rule.Writes) != 1 {
		t.Fatalf("V4 grant %v", actual)
	}
	id := actual[0].ID
	first := take(d.Preview(ctx, id, []string{"develop"}))(t)
	full := take(d.Publish(ctx, first.Digest, limit, true, false))(t)
	t.Log("V4 Accept full", peer("L", "accept", full.Path), full.Size)
	receipt := peer("L", "send")
	ok(t, d.Control(ctx, receipt))
	ok(t, d.Control(ctx, receipt))
	if take(d.Preview(ctx, id, []string{"develop"}))(t).Size != 0 {
		t.Fatal("not empty")
	}
	git(t, bare, "update-ref", "refs/heads/develop", "refs/heads/review")
	trial := take(d.Preview(ctx, id, []string{"develop"}))(t)
	delta := take(d.Publish(ctx, trial.Digest, limit, false, false))(t)
	t.Log("V4 Accept incremental", peer("L", "accept", delta.Path), delta.Size)
	bad := readFile(t, delta.Path)
	bad[80] ^= 1
	makeFile(t, root, "bad.gbx", string(bad))
	result, err := runPeer(build, dll, filepath.Join(root, "v4-L"), "L", "accept", filepath.Join(root, "bad.gbx"))
	if err == nil {
		t.Fatal("V4 accepted damaged")
	}
	t.Log("V4拒绝损坏包", strings.Split(result, "\n")[0])
	var v4Settings struct{ Device string }
	ok(t, json.Unmarshal(readFile(t, filepath.Join(root, "v4-L", "settings.json")), &v4Settings))
	_, err = loadIdentity(v4Settings.Device, false)
	rejects(t, err, "V5 CNG 身份不可用")
	t.Logf("PASS V5 D → V4 L 原版 Session.cs 导入邀请/授权，V4 → V5 应答完整指纹通过；同 GUID 的 V4 CNG 密钥不在 V5 命名空间")

	// V4 server -> V5 client: V4's RSACng export is verified and V4 verifies V5's reply.
	v4DPrint := peer("D", "fingerprint")
	invite = peer("D", "export", relay)
	equal(t, take(l.InspectCard(invite))(t).Fingerprint, v4DPrint)
	importOK(t, l, invite, "invite")
	v5Reply := filepath.Join(relay, "v5-reply.gbpair")
	ok(t, l.ExportCard(v5Reply, "reply"))
	equal(t, peer("D", "import", v5Reply, fingerprint(l.state.Public)), "[]")
	peer("D", "add", "from-v4", bare, "develop,review", "review>review")
	grant = peer("D", "export", relay)
	importOK(t, l, grant, "grant")
	device := take(l.Device())(t)
	if len(device.Projects) != 1 || device.Projects[0].Name != "from-v4" || len(device.Projects[0].Card.Rule.Writes) != 1 {
		t.Fatal(fmt.Sprintf("V5 grant %v", device.Projects))
	}
	sample := peer("D", "send", "review")
	m := take(readWire(readFile(t, sample), l.state.Peer, l.state.Pair, "D"))(t)
	t.Log("V4 live → V5", m.Items[0].Heads)
	wrongDir := filepath.Join(root, "empty")
	ok(t, os.Mkdir(wrongDir, 0700))
	bindOK(t, l, device.Projects[0].Card.ID, wrongDir)
	t.Logf("PASS V4 D → V5 L 原版 Session.cs 邀请及带回交映射的项目授权，V5 → V4 应答通过，V5 空目录绑定通过")
}
