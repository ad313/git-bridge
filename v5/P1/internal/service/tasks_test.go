package service

import (
	"testing"
	"time"
)

func TestRequests(t *testing.T) {
	tasks := New()
	id := "126b1329-fd15-41fe-b6ad-fb87506785cf"
	if tasks.Run(id, "git") == nil || tasks.Run("bad", "view") == nil {
		t.Fatal("invalid request accepted")
	}
	done := make(chan error, 1)
	go func() { done <- tasks.Run(id, "confirm") }()
	for i := 0; i < 100; i++ {
		tasks.mu.Lock()
		active := tasks.running[id] != nil
		tasks.mu.Unlock()
		if active {
			break
		}
		time.Sleep(time.Millisecond)
	}
	if tasks.Run(id, "confirm") == nil {
		t.Fatal("duplicate accepted")
	}
	tasks.Cancel(id)
	if <-done == nil {
		t.Fatal("cancel ignored")
	}
	if tasks.Run(id, "view") != nil {
		t.Fatal("view failed")
	}
}
