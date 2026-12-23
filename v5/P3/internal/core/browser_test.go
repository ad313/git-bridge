package core

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"

	"github.com/google/uuid"
)

func captureBrowser(t *testing.T, d, l *Core, id1, id2, work, invitation string) {
	t.Helper()
	projectRoot := take(filepath.Abs("../.."))(t)
	secret := uuid.NewString()
	fixture := http.NewServeMux()
	fixture.Handle("/", http.FileServer(http.Dir(filepath.Join(projectRoot, "dist"))))
	newClient := newDevice(t, filepath.Join(t.TempDir(), "browser-pair"), "L")
	for role, instance := range map[string]*Core{"server": d, "client": l, "pair": newClient} {
		role, c := role, instance
		fixture.HandleFunc("POST /"+secret+"/"+role, func(w http.ResponseWriter, r *http.Request) {
			var call struct {
				Action string
				Args   []json.RawMessage
			}
			w.Header().Set("Content-Type", "application/json")
			if r.Header.Get("Origin") != "http://"+r.Host || json.NewDecoder(http.MaxBytesReader(w, r.Body, 8192)).Decode(&call) != nil {
				http.Error(w, "invalid", 400)
				return
			}
			var result any
			var err error
			str := func(i int) string {
				var arg string
				if i < len(call.Args) {
					_ = json.Unmarshal(call.Args[i], &arg)
				}
				return arg
			}
			number := func(i int) int {
				var arg int
				if i < len(call.Args) {
					_ = json.Unmarshal(call.Args[i], &arg)
				}
				return arg
			}
			ctx := r.Context()
			switch call.Action {
			case "Device":
				result, err = c.Device()
			case "Choose":
				if role != "pair" || str(0) != "card" {
					http.Error(w, "unsupported selection", 400)
					return
				}
				result = map[string]string{"Name": "invite.gbpair", "Token": "fixture-invitation"}
			case "InspectCard", "ImportCard":
				if role != "pair" || str(0) != "fixture-invitation" {
					http.Error(w, "unsupported card", 400)
					return
				}
				if call.Action == "InspectCard" {
					result, err = c.InspectCard(invitation)
				} else {
					err = c.ImportCard(invitation, str(1), str(2))
				}
			case "RepoStatus":
				result, err = c.RepoStatus(ctx, str(1))
			case "Commits":
				result, err = c.Commits(ctx, str(1), str(2), str(3), str(4), number(5))
			case "Scope":
				result, err = c.Combined(ctx, str(1), str(2), str(3), str(4), str(5))
			case "Lines":
				result, err = c.Lines(ctx, str(1), str(2), str(3), str(4), str(5), number(6))
			case "Detail":
				result, err = c.Detail(ctx, str(1), str(2), str(3))
			case "PrepareCheckout":
				result, err = c.PrepareCheckout(ctx, str(0), str(1))
			case "ConfirmCheckout":
				err = c.ConfirmCheckout(str(0))
			case "DiscardPlans":
				c.DiscardPlans()
			case "CancelRead":
			default:
				http.Error(w, "unsupported", 400)
				return
			}
			if err != nil {
				_ = json.NewEncoder(w).Encode(map[string]string{"error": err.Error()})
				return
			}
			_ = json.NewEncoder(w).Encode(map[string]any{"value": result})
		})
	}
	server := httptest.NewServer(fixture)
	defer server.Close()
	script := "tests/browser.cjs"
	if l == nil {
		script = "tests/viewer.cjs"
	}
	cmd := exec.Command("node", script, server.URL, secret, id1, id2, work)
	cmd.Dir = projectRoot
	output, err := cmd.CombinedOutput()
	t.Log(strings.TrimSpace(string(output)))
	if err != nil {
		t.Fatal(err)
	}
	if l == nil {
		return
	}
	if _, err = l.RepoStatus(context.Background(), id1); err != nil {
		t.Fatal(err)
	}
}

func useBrowser() bool { return os.Getenv("GITBRIDGE_P2_BROWSER") == "1" }
