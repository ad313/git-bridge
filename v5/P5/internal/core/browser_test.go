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
			case "InspectImport":
				result, err = c.InspectImport(ctx, invitation)
			case "AcceptImport":
				err = c.AcceptImport(ctx, str(0))
			case "Inbox":
				result = c.Inbox()
			case "CheckUpdate":
				result, err = c.CheckUpdate(ctx, str(0))
			case "ApplyUpdate":
				err = c.ApplyUpdate(str(0))
			case "CancelImport":
				c.CancelImport()
			case "Preview":
				var branches []string
				_ = json.Unmarshal(call.Args[1], &branches)
				result, err = c.Preview(ctx, str(0), branches)
			case "Publish":
				result, err = c.Publish(ctx, str(0), number(1), string(call.Args[2]) == "true", string(call.Args[3]) == "true")
			case "Retrieve":
				result, err = c.Retrieve(str(0), string(call.Args[1]) == "true")
			case "Outbox":
				result = c.Outbox()
			case "CancelExport":
				c.CancelExport()
			case "Device":
				result, err = c.Device()
			case "Control":
				if work == "P4" && role == "server" {
					err = c.Control(ctx, invitation)
				} else {
					err = invalid
				}
			case "Choose":
				if strings.HasPrefix(work, "P5") && str(0) == "import" {
					result = map[string]string{"Token": "input"}
					break
				}
				if work == "P4" && str(0) == "control" {
					result = map[string]string{"Token": "catalog"}
					break
				}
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
	if work == "P4" {
		script = "tests/export.cjs"
	}
	if strings.HasPrefix(work, "P5") {
		script = "tests/import.cjs"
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
	if work == "P4" {
		id1 = l.state.Projects[0].Card.ID
		box := d.Outbox()
		if len(box) != 1 || box[0].Ranges[0].Base != d.state.Exchange.Known[keyOf(id1, "develop")].Oids[0] || box[0].Ranges[0].Net != 4 || box[0].Ranges[0].Changes != 12 || box[0].Transferred == "" {
			t.Fatal("P4 persisted range mismatch")
		}
		t.Log("T15 A→D", box[0].Ranges[0].Base, box[0].Ranges[0].Tip, len(box[0].Ranges[0].Files), "paths", box[0].Size, "bytes")
	}
	if _, err = l.RepoStatus(context.Background(), id1); err != nil {
		t.Fatal(err)
	}
}

func useBrowser() bool { return os.Getenv("GITBRIDGE_P2_BROWSER") == "1" }
