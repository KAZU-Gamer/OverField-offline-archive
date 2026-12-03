// Replacement for OverField's QuickSDK login window (PCSDKUI.exe).
// The game hosts the named pipe \\.\pipe\quickpc<gamePid> and expects UTF-8 JSON
// messages, one per connection: {"action":"init"} then {"action":"loginSuccess",...}.
package main

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unsafe"
)

var logPath string

func logf(format string, a ...any) {
	f, err := os.OpenFile(logPath, os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0644)
	if err != nil {
		return
	}
	defer f.Close()
	fmt.Fprintf(f, "%s: %s\r\n", time.Now().Format("2006/01/02 15:04:05"), fmt.Sprintf(format, a...))
}

type procInfo struct {
	pid, ppid uint32
	name      string
}

func processes() []procInfo {
	snap, err := syscall.CreateToolhelp32Snapshot(syscall.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return nil
	}
	defer syscall.CloseHandle(snap)
	var e syscall.ProcessEntry32
	e.Size = uint32(unsafe.Sizeof(e))
	var out []procInfo
	for err = syscall.Process32First(snap, &e); err == nil; err = syscall.Process32Next(snap, &e) {
		out = append(out, procInfo{e.ProcessID, e.ParentProcessID, syscall.UTF16ToString(e.ExeFile[:])})
	}
	return out
}

func gamePid() int {
	if v, err := strconv.Atoi(os.Getenv("OF_GAME_PID")); err == nil {
		return v
	}
	ps := processes()
	me := uint32(os.Getpid())
	var parent uint32
	for _, p := range ps {
		if p.pid == me {
			parent = p.ppid
		}
	}
	for _, p := range ps {
		if p.pid == parent && strings.EqualFold(p.name, "launcher.exe") {
			return int(parent)
		}
	}
	for _, p := range ps {
		if strings.EqualFold(p.name, "launcher.exe") {
			return int(p.pid)
		}
	}
	return int(parent)
}

func send(pid int, msg string) bool {
	path := fmt.Sprintf(`\\.\pipe\quickpc%d`, pid)
	for i := 0; i < 150; i++ {
		f, err := os.OpenFile(path, os.O_RDWR, 0)
		if err == nil {
			_, werr := f.Write([]byte(msg))
			time.Sleep(100 * time.Millisecond)
			f.Close()
			if werr == nil {
				logf("sent to %s: %s", path, msg)
				return true
			}
			err = werr
		}
		if i%10 == 0 {
			logf("pipe %s not ready: %v", path, err)
		}
		time.Sleep(200 * time.Millisecond)
	}
	return false
}

func main() {
	exe, _ := os.Executable()
	dir := filepath.Dir(exe)
	logPath = filepath.Join(dir, "fake_sdk_log.txt")
	args := strings.Join(os.Args[1:], " ")
	logf("start args: %s", args)
	if args != "" && !strings.Contains(args, "callLogin") {
		logf("non-login action ignored")
		return
	}
	cfg := struct {
		UID      string `json:"uid"`
		Username string `json:"username"`
	}{"10000001", "offline@local"}
	if b, err := os.ReadFile(filepath.Join(dir, "fake_sdk.json")); err == nil {
		_ = json.Unmarshal(b, &cfg)
	}
	pid := gamePid()
	logf("game pid %d", pid)
	if !send(pid, `{"action":"init","params":{}}`) {
		os.Exit(1)
	}
	time.Sleep(500 * time.Millisecond)
	login := map[string]any{
		"action": "loginSuccess",
		"params": map[string]string{
			"authToken": "offline-" + cfg.UID, "timeleft": "-1", "uid": cfg.UID,
			"userToken": "offline-" + cfg.UID, "username": cfg.Username,
		},
	}
	b, _ := json.Marshal(login)
	if !send(pid, string(b)) {
		os.Exit(1)
	}
}
