package main

import (
	"embed"
	"gitbridge/p1/internal/service"
	"github.com/wailsapp/wails/v2"
	"github.com/wailsapp/wails/v2/pkg/options"
	"github.com/wailsapp/wails/v2/pkg/options/assetserver"
	"github.com/wailsapp/wails/v2/pkg/options/windows"
	"log"
	"os"
)

//go:embed all:dist
var assets embed.FS

type Bridge struct{ tasks *service.Tasks }

func (b *Bridge) Run(id, action string) error { return b.tasks.Run(id, action) }
func (b *Bridge) Cancel(id string) error      { return b.tasks.Cancel(id) }
func main() {
	err := wails.Run(&options.App{Title: "GitBridge V5 · P1", Width: 1440, Height: 900, MinWidth: 800, MinHeight: 420, AssetServer: &assetserver.Options{Assets: assets}, Bind: []interface{}{&Bridge{service.New()}}, Windows: &windows.Options{DisablePinchZoom: true, WebviewUserDataPath: os.Getenv("GB_P1_TEST_PROFILE")}})
	if err != nil {
		log.Fatal(err)
	}
}
