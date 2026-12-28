// SPDX-License-Identifier: AGPL-3.0-only
// Injected only by go_transport.py into the Sub2API handler unit tests.
// Use real grant, quote, preflight and receipt handlers, never an upstream.
package handler

import (
	"bufio"
	"context"
	"crypto/sha256"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/Wei-Shaw/sub2api/internal/config"
	"github.com/Wei-Shaw/sub2api/internal/service"
	"github.com/gin-gonic/gin"
	"github.com/stretchr/testify/require"
)

type localVideoLedger struct {
	service.RHVideoStore
	task *service.RHVideoTask
}

func (m *localVideoLedger) GetByIdempotencyKey(_ context.Context, digest string, uid, kid, gid int64) (*service.RHVideoTask, error) {
	if m.task == nil || uid != 1 || kid != 11 || gid != 33 || m.task.IdempotencyKey != digest {
		return nil, service.ErrRHVideoNotFound
	}
	return m.task, nil
}

func TestLauncherVideoWire(t *testing.T) {
	gin.SetMode(gin.TestMode)
	cfg := &config.Config{LauncherVideo: config.LauncherVideoConfig{GroupID: 33, DeviceIDs: map[int64]struct{}{7: {}}}}
	cfg.JWT.Secret = strings.Repeat("test-only-", 5)
	u := &service.User{ID: 1, Balance: 4, Status: service.StatusActive, TokenVersionResolved: true}
	g := &service.Group{ID: 33, RateMultiplier: 1.5, Platform: service.PlatformOpenAI, Status: service.StatusActive, SubscriptionType: service.SubscriptionTypeStandard, AllowImageGeneration: true, ModelAllowlist: service.GroupModelAllowlist{Enabled: true, Models: []string{"rh-seedance-2.0-mini"}}}
	repo := &videoDeviceKeys{&imageDeviceKeys{device: service.LauncherGrant{KeyID: 7, UserID: 1, BillingKey: "aw-device:" + strings.Repeat("a", 64), ExpiresAt: time.Now().Add(time.Hour)}, key: service.APIKey{ID: 11, UserID: 1, User: u, GroupID: &g.ID, Group: g, Status: service.StatusActive}}}
	svc := service.NewAPIKeyService(repo, imageUsers{u: u}, imageGroups{g: g}, imageSubscriptions{}, nil, nil, cfg)
	h := ProvideAPIKeyHandler(svc, service.NewImageTaskService(nil))
	mem := &localVideoLedger{}
	gw := &service.OpenAIGatewayService{}
	gw.RHVideo = service.NewRHVideoRuntime(gw, mem, nil)
	v := &OpenAIGatewayHandler{gatewayService: gw}
	router := gin.New()
	var mu sync.Mutex
	var posts, lookups int
	router.Use(func(c *gin.Context) {
		mu.Lock()
		defer mu.Unlock()
		c.Next()
	})
	launch := router.Group("/api/v1/launcher")
	launch.POST("/video", h.LauncherVideo)
	launch.POST("/video-quote", h.LauncherVideoQuote)
	launch.POST("/video-token", h.LauncherVideoToken)
	launch.GET("/status", h.LauncherStatus)
	key := func(c *gin.Context) *service.APIKey {
		bearer := strings.TrimPrefix(c.GetHeader("Authorization"), "Bearer ")
		k, err := svc.GatewayCredential(c.Request.Context(), bearer, c.Request.Method, c.Request.URL.Path)
		if err != nil {
			c.AbortWithStatus(http.StatusUnauthorized)
			return nil
		}
		return k
	}
	router.POST(service.LauncherVideoTasks, func(c *gin.Context) {
		posts++
		k := key(c)
		if k == nil {
			return
		}
		body, err := io.ReadAll(http.MaxBytesReader(c.Writer, c.Request.Body, 32768))
		if err != nil || mem.task != nil {
			c.AbortWithStatus(http.StatusConflict)
			return
		}
		if v.rhVideoPreflight(c, k, "rh-seedance-2.0-mini", body) {
			return
		}
		mem.task = &service.RHVideoTask{ID: "rhv_052f532a-6288-42a4-8ebc-811f2fdc3bc4",
			IdempotencyKey: fmt.Sprintf("%x", sha256.Sum256([]byte(c.GetHeader("Idempotency-Key")))),
			RequestHash:    fmt.Sprintf("%x", sha256.Sum256(body)), Model: "rh-seedance-2.0-mini", Resolution: "480p",
			DurationSeconds: 4, Status: "succeeded", ActualCost: 1.71, UpdatedAt: time.Now(), CreatedAt: time.Now(),
			VideoURL: "https://fixture.invalid/only.mp4?hidden=fixture"}
		// Lose the receipt after admission. A second POST is always a test failure.
		conn, _, err := c.Writer.Hijack()
		if err != nil {
			t.Error("could not simulate a lost response")
			return
		}
		_ = conn.Close()
	})
	router.GET(service.LauncherVideoTasks+"/:task_id", func(c *gin.Context) {
		k := key(c)
		if k == nil {
			return
		}
		lookups++
		v.rhVideoRead(c, k)
	})
	server := httptest.NewServer(router)
	fmt.Println("READY", server.URL)
	stop, _ := bufio.NewReader(os.Stdin).ReadString('\n')
	server.Close()
	require.Equal(t, "done\n", stop)
	require.NotNil(t, mem.task)
	require.Equal(t, 1, posts)
	require.Equal(t, 1, lookups)
}
