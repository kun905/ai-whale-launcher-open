//go:build unit

// SPDX-License-Identifier: AGPL-3.0-only
// Overlay this file as backend/internal/handler/m75_gateway_test.go in the
// sub2api checkout. Only loopback HTTP and optional test file handoff are used.
package handler

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"image/png"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/Wei-Shaw/sub2api/internal/config"
	"github.com/Wei-Shaw/sub2api/internal/server/middleware"
	"github.com/Wei-Shaw/sub2api/internal/service"
	"github.com/gin-gonic/gin"
	"github.com/stretchr/testify/require"
)

type m75Replay struct {
	home, bridge               string
	mu                         sync.Mutex
	first, second              []byte
	models                     []string
	edits, rejectedRefs        int
	hosted                     bool
	linkReads, linkSettlements int
}

// Simulate a provider which ignored response_format on the second edit.
// The URL is reserved for tests. No socket, remote request or real charge.
func (r *m75Replay) RoundTrip(req *http.Request) (*http.Response, error) {
	if req.Method != http.MethodGet || req.URL.String() != "https://cdn.example.invalid/result?signature=fixture" ||
		req.Header.Get("Authorization") != "" || req.Header.Get("Cookie") != "" {
		return nil, errors.New("unexpected provider result request")
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	r.linkReads++
	return &http.Response{StatusCode: 200, ContentLength: int64(len(r.second)),
		Body: io.NopCloser(bytes.NewReader(r.second))}, nil
}

// Hold the first offline edit until Python has closed the Codex thread and
// the entire app-server. The detached worker must still receive this reply.
func (r *m75Replay) awaitRelease(ctx context.Context) bool {
	ctx, cancel := context.WithTimeout(ctx, 40*time.Second)
	defer cancel()
	tick := time.NewTicker(50 * time.Millisecond)
	defer tick.Stop()
	for {
		select {
		case <-ctx.Done():
			return false
		case <-tick.C:
			if _, err := os.Stat(filepath.Join(r.home, "stop")); err == nil {
				return false
			}
			if _, err := os.Stat(filepath.Join(r.home, "release-edit")); err == nil {
				return true
			}
		}
	}
}

type m75Request struct {
	Model  string `json:"model"`
	Prompt string `json:"prompt"`
	Size   string `json:"size"`
}

// The optional bridge only exchanges local files with its caller. No API
// credentials enter this process and it cannot call a remote generator.
func m75Publish(path string, data []byte) error {
	if _, err := os.Lstat(path); !errors.Is(err, os.ErrNotExist) {
		return errors.New("existing bridge output")
	}
	f, err := os.OpenFile(path+".tmp", os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return err
	}
	_, err = f.Write(data)
	closed := f.Close()
	if err != nil {
		return err
	}
	if closed != nil {
		return closed
	}
	return os.Rename(path+".tmp", path)
}

func m75ReadPNG(path string) ([]byte, error) {
	info, err := os.Lstat(path)
	if err != nil {
		return nil, err
	}
	if !info.Mode().IsRegular() || info.Size() <= 0 || info.Size() > 12<<20 {
		return nil, errors.New("invalid bridge file")
	}
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	data, err := io.ReadAll(io.LimitReader(f, (12<<20)+1))
	if err != nil || int64(len(data)) != info.Size() {
		return nil, errors.New("invalid bridge size")
	}
	cfg, err := png.DecodeConfig(bytes.NewReader(data))
	if err != nil || cfg.Width < 1 || cfg.Height < 1 || cfg.Width > 8192 || cfg.Height > 8192 || cfg.Width*cfg.Height > 16<<20 {
		return nil, errors.New("invalid bridge image dimensions")
	}
	if _, err = png.Decode(bytes.NewReader(data)); err != nil {
		return nil, err
	}
	return data, nil
}

func (r *m75Replay) exchange(ctx context.Context, req m75Request, reference []byte) ([]byte, error) {
	ctx, cancel := context.WithTimeout(ctx, 600*time.Second)
	defer cancel()
	name := "first"
	if len(reference) > 0 {
		name = "second"
	}
	stop := filepath.Join(r.bridge, "stop")
	if _, err := os.Lstat(stop); !errors.Is(err, os.ErrNotExist) {
		return nil, errors.New("bridge stopped")
	}
	if len(reference) > 0 {
		if err := m75Publish(filepath.Join(r.bridge, "reference.png"), reference); err != nil {
			return nil, err
		}
	}
	body, err := json.Marshal(req)
	if err != nil {
		return nil, err
	}
	if err = m75Publish(filepath.Join(r.bridge, name+".request.json"), body); err != nil {
		return nil, err
	}
	tick := time.NewTicker(100 * time.Millisecond)
	defer tick.Stop()
	for {
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case <-tick.C:
			if _, err := os.Lstat(stop); !errors.Is(err, os.ErrNotExist) {
				return nil, errors.New("bridge stopped")
			}
			data, err := m75ReadPNG(filepath.Join(r.bridge, name+".png"))
			if errors.Is(err, os.ErrNotExist) {
				continue
			}
			if err != nil {
				return nil, err
			}
			r.mu.Lock()
			defer r.mu.Unlock()
			if name == "first" {
				r.first = data
			} else {
				if bytes.Equal(data, r.first) {
					return nil, errors.New("bridge edit unchanged")
				}
				r.second = data
			}
			return data, nil
		}
	}
}

// SubmitLocal executes this substitute upstream only for new claims.
// Compare the uploaded reference itself, not a caller-supplied hash or name.
func (r *m75Replay) execute(_ string, c *gin.Context) {
	var req m75Request
	var reference []byte
	edit := c.Request.URL.Path == "/v1/images/edits"
	if edit {
		if err := c.Request.ParseMultipartForm(16 << 20); err != nil {
			c.AbortWithStatus(400)
			return
		}
		defer c.Request.MultipartForm.RemoveAll()
		req = m75Request{Model: c.Request.FormValue("model"), Prompt: c.Request.FormValue("prompt"), Size: c.Request.FormValue("size")}
		file, _, err := c.Request.FormFile("image")
		if err != nil {
			c.AbortWithStatus(400)
			return
		}
		defer file.Close()
		reference, err = io.ReadAll(io.LimitReader(file, (12<<20)+1))
		if err != nil || len(reference) == 0 {
			c.AbortWithStatus(422)
			return
		}
	} else if c.Request.URL.Path != "/v1/images/generations" || json.NewDecoder(c.Request.Body).Decode(&req) != nil {
		c.AbortWithStatus(400)
		return
	}
	// Reserve each bridge operation once before emitting any request. A
	// timeout, duplicate HTTP submission or failed edit must never re-emit it.
	r.mu.Lock()
	if r.bridge != "" && ((!edit && len(r.models) != 0) || (edit && len(r.models) != 1)) {
		r.mu.Unlock()
		c.AbortWithStatus(409)
		return
	}
	output := r.first
	if edit {
		expected := r.first
		if r.edits > 0 {
			expected = r.second
		}
		if len(r.models) == 0 || !bytes.Equal(reference, expected) {
			r.rejectedRefs++
			r.mu.Unlock()
			c.AbortWithStatus(422)
			return
		}
		r.edits++
		output = r.second
	}
	r.models = append(r.models, req.Model)
	wait := r.bridge == "" && edit && r.edits == 1
	link := r.hosted && edit && r.edits == 2
	r.mu.Unlock()
	if wait && !r.awaitRelease(c.Request.Context()) {
		c.AbortWithStatus(http.StatusGatewayTimeout)
		return
	}
	if r.bridge != "" {
		var err error
		output, err = r.exchange(c.Request.Context(), req, reference)
		if err != nil {
			c.AbortWithStatus(502)
			return
		}
	}
	encoded := base64.StdEncoding.EncodeToString(output)
	item := gin.H{"b64_json": encoded}
	if r.bridge == "" {
		// Simulate two compatible-relay responses. Only the Go gateway should
		// normalize these. The Windows worker still requires canonical base64.
		if link {
			item = gin.H{"url": "https://cdn.example.invalid/result?signature=fixture"}
			key, _ := middleware.GetAPIKeyFromContext(c)
			new(OpenAIGatewayHandler).submitImageUsage(c, key, func(context.Context) {
				r.mu.Lock()
				defer r.mu.Unlock()
				r.linkSettlements++
			})
		} else if edit {
			item = gin.H{"image_base64": strings.TrimRight(encoded, "=")}
		} else {
			item = gin.H{"url": "data:image/png;base64," + encoded[:8] + "\r\n" + encoded[8:]}
		}
	}
	c.JSON(200, gin.H{"data": []gin.H{item}})
}

// Only the explicitly selected PostgreSQL overlay supplies extra routes and
// production image authentication. The default binary has no database setup.
type m75DeviceProfile struct {
	svc   *service.APIKeyService
	tasks *service.ImageTaskService
	stats func(context.Context, gin.H) error
	mount func(*gin.Engine, *APIKeyHandler, *AsyncImageHandler)
}

func m75MemoryDevice(_ *testing.T, cfg *config.Config) m75DeviceProfile {
	user := &service.User{ID: 1, Username: "M75", Email: "fixture@example.invalid", Balance: 2, Status: service.StatusActive, TokenVersionResolved: true}
	group := &service.Group{ID: 14, Name: "M75 replay", Platform: service.PlatformOpenAI, Status: service.StatusActive, SubscriptionType: service.SubscriptionTypeStandard, AllowImageGeneration: true}
	keys := &imageDeviceKeys{
		device: service.LauncherGrant{KeyID: 9, UserID: 1, BillingKey: "aw-device:" + strings.Repeat("a", 64), ExpiresAt: time.Now().Add(time.Hour)},
		key:    service.APIKey{ID: 11, UserID: 1, User: user, GroupID: &group.ID, Group: group, Status: service.StatusActive},
	}
	return m75DeviceProfile{
		svc:   service.NewAPIKeyService(keys, imageUsers{u: user}, imageGroups{g: group}, imageSubscriptions{}, nil, nil, cfg),
		tasks: service.NewImageTaskService(nil).WithLauncherRequests(&launcherTestLedger{}),
		stats: func(_ context.Context, counts gin.H) error {
			counts["allocations"] = keys.allocations
			return nil
		},
	}
}

func TestM75Gateway(t *testing.T) {
	runM75Gateway(t, m75MemoryDevice)
}

func runM75Gateway(t *testing.T, setup func(*testing.T, *config.Config) m75DeviceProfile) {
	home := os.Getenv("M75_HOME")
	if home == "" {
		t.Skip("run only in an isolated M7.5 replay directory")
	}
	require.True(t, filepath.IsAbs(home))
	read := func(name string) []byte {
		data, err := os.ReadFile(filepath.Join(home, name))
		require.NoError(t, err)
		require.LessOrEqual(t, len(data), 12<<20)
		require.Equal(t, "image/png", http.DetectContentType(data))
		return data
	}
	replay := &m75Replay{home: home, models: []string{}}
	runLimit, writeLimit := 180*time.Second, time.Minute
	if flag, err := os.Lstat(filepath.Join(home, "bridge.flag")); err == nil {
		require.True(t, flag.Mode().IsRegular())
		for _, name := range []string{"first.png", "second.png", "first.request.json", "second.request.json", "reference.png", "stop"} {
			_, err := os.Lstat(filepath.Join(home, name))
			require.ErrorIs(t, err, os.ErrNotExist, "bridge directory needs to be fresh")
		}
		replay.bridge = home
		runLimit, writeLimit = 1300*time.Second, 610*time.Second
	} else {
		require.ErrorIs(t, err, os.ErrNotExist)
		replay.first, replay.second = read("first.png"), read("second.png")
		require.False(t, bytes.Equal(replay.first, replay.second))
	}
	cfg := &config.Config{LauncherImage: config.LauncherImageConfig{GroupID: 14, Models: "gpt-image-2,gpt-image-2.5-sunburst,gpt-image-2.5-flare,gpt-image-2.6-flare,gpt-image-2.6-sunburst"}}
	cfg.LauncherImage.DeviceIDs = map[int64]struct{}{9: {}}
	secret := make([]byte, 32)
	_, err := rand.Read(secret)
	require.NoError(t, err)
	cfg.JWT.Secret = base64.RawURLEncoding.EncodeToString(secret)
	// Neither mode has Redis, an uploader or a paid upstream.
	profile := setup(t, cfg)
	device := ProvideAPIKeyHandler(profile.svc, profile.tasks)
	images := &AsyncImageHandler{tasks: profile.tasks, execute: replay.execute}
	if profile.mount == nil && replay.bridge == "" {
		replay.hosted = true
		images.launcherResult = newLauncherResultReader(cfg)
		images.launcherResult.transport = replay
	}
	gin.SetMode(gin.TestMode)
	router := gin.New()
	var deviceMu sync.Mutex
	statusChecks, tokens, polls, posts, lost := 0, 0, 0, 0, 0
	// imageDeviceKeys is a unit-test fixture, not a concurrent database.
	router.Use(func(c *gin.Context) {
		if len(c.Request.Header.Values("Authorization")) > 1 {
			c.AbortWithStatus(401)
			return
		}
		if strings.HasPrefix(c.Request.URL.Path, "/api/v1/launcher/") {
			if profile.mount == nil && launcherBearer(c) != "awdev_"+strings.Repeat("b", 64) {
				c.AbortWithStatus(401)
				return
			}
			deviceMu.Lock()
			defer deviceMu.Unlock()
			if c.Request.URL.Path == "/api/v1/launcher/status" {
				statusChecks++
			}
			c.Next()
			if c.Request.URL.Path == "/api/v1/launcher/image-token" && c.Writer.Status() == http.StatusOK {
				tokens++
			}
			return
		}
		if profile.mount == nil && strings.HasPrefix(c.Request.URL.Path, "/v1/images/") {
			bearer := launcherBearer(c)
			if !strings.HasPrefix(bearer, "awi1_") {
				c.AbortWithStatus(401)
				return
			}
			deviceMu.Lock()
			key, err := profile.svc.GatewayCredential(c.Request.Context(), bearer, c.Request.Method, c.Request.URL.Path)
			deviceMu.Unlock()
			if err != nil || key == nil || !key.LauncherImage {
				c.AbortWithStatus(401)
				return
			}
			c.Set(string(middleware.ContextKeyAPIKey), key)
		}
		c.Next()
	})
	router.GET("/api/v1/launcher/status", device.LauncherStatus)
	router.POST("/api/v1/launcher/image", device.LauncherImage)
	router.POST("/api/v1/launcher/image-token", device.LauncherImageToken)
	if profile.mount == nil {
		router.POST("/v1/images/generations/local", images.SubmitLocal)
		router.POST("/v1/images/edits/local", images.SubmitLocal)
	} else {
		profile.mount(router, device, images)
	}
	router.GET("/m75/stats", func(c *gin.Context) {
		deviceMu.Lock()
		defer deviceMu.Unlock()
		replay.mu.Lock()
		defer replay.mu.Unlock()
		counts := gin.H{"submits": len(replay.models), "edits": replay.edits,
			"matched_refs": replay.edits, "rejected_refs": replay.rejectedRefs, "posts": posts, "lost": lost,
			"link_reads": replay.linkReads, "link_settlements": replay.linkSettlements,
			"status_checks": statusChecks, "tokens": tokens, "polls": polls, "models": append([]string{}, replay.models...)}
		if err := profile.stats(c.Request.Context(), counts); err != nil {
			c.AbortWithStatus(500)
			return
		}
		c.JSON(200, counts)
	})
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	require.NoError(t, err)
	defer listener.Close()
	_, port, err := net.SplitHostPort(listener.Addr().String())
	require.NoError(t, err)
	// After the mock upstream has completed a paid operation, drop one
	// entire TCP response. There is no remote result store for a retry.
	handler := http.HandlerFunc(func(w http.ResponseWriter, req *http.Request) {
		drop := false
		if strings.HasPrefix(req.URL.Path, "/v1/images/") {
			deviceMu.Lock()
			switch req.Method {
			case http.MethodGet:
				polls++
			case http.MethodPost:
				posts++
				_, err := os.Stat(filepath.Join(home, "disconnect.flag"))
				drop = replay.bridge == "" && lost == 0 && err == nil
			}
			deviceMu.Unlock()
		}
		if drop {
			response := httptest.NewRecorder()
			router.ServeHTTP(response, req)
			if response.Code == http.StatusOK && response.Body.Len() > 0 {
				deviceMu.Lock()
				lost++
				deviceMu.Unlock()
				panic(http.ErrAbortHandler)
			}
			w.WriteHeader(response.Code)
			return
		}
		router.ServeHTTP(w, req)
	})
	server := &http.Server{Handler: handler, ReadTimeout: 15 * time.Second, WriteTimeout: writeLimit, IdleTimeout: 10 * time.Second}
	done := make(chan error, 1)
	go func() { done <- server.Serve(listener) }()
	defer server.Close()
	ready := filepath.Join(home, "port.txt")
	require.NoError(t, os.WriteFile(ready+".tmp", []byte(port), 0600))
	require.NoError(t, os.Rename(ready+".tmp", ready))
	ticker := time.NewTicker(100 * time.Millisecond)
	defer ticker.Stop()
	deadline := time.NewTimer(runLimit)
	defer deadline.Stop()
	for {
		select {
		case err := <-done:
			t.Fatalf("replay listener stopped: %v", err)
		case <-deadline.C:
			return
		case <-ticker.C:
			if _, err := os.Stat(filepath.Join(home, "stop")); err == nil {
				return
			}
		}
	}
}
