package service

import (
	"errors"
	"regexp"
	"sync"
	"time"
)

var valid = regexp.MustCompile("^[a-f0-9-]{36}$")

type Tasks struct {
	mu      sync.Mutex
	running map[string]chan struct{}
}

func New() *Tasks { return &Tasks{running: make(map[string]chan struct{})} }
func (t *Tasks) Run(id, action string) error {
	if !valid.MatchString(id) || (action != "view" && action != "confirm") {
		return errors.New("参数无效")
	}
	t.mu.Lock()
	if len(t.running) >= 8 || t.running[id] != nil {
		t.mu.Unlock()
		return errors.New("请求忙")
	}
	stop := make(chan struct{})
	t.running[id] = stop
	t.mu.Unlock()
	defer func() { t.mu.Lock(); delete(t.running, id); t.mu.Unlock() }()
	select {
	case <-stop:
		return errors.New("已取消")
	case <-time.After(240 * time.Millisecond):
		return nil
	}
}
func (t *Tasks) Cancel(id string) error {
	if !valid.MatchString(id) {
		return errors.New("参数无效")
	}
	t.mu.Lock()
	defer t.mu.Unlock()
	if stop := t.running[id]; stop != nil {
		select {
		case <-stop:
		default:
			close(stop)
		}
	}
	return nil
}
