//go:build unit

// SPDX-License-Identifier: AGPL-3.0-only
// Optional handler overlay for interop.py --postgres. Never compiled into
// the default replay, the paid bridge or a production binary.
package handler

import (
	"bytes"
	"context"
	"database/sql"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"entgo.io/ent/dialect"
	entsql "entgo.io/ent/dialect/sql"
	dbent "github.com/Wei-Shaw/sub2api/ent"
	_ "github.com/Wei-Shaw/sub2api/ent/runtime"
	"github.com/Wei-Shaw/sub2api/internal/config"
	"github.com/Wei-Shaw/sub2api/internal/repository"
	"github.com/Wei-Shaw/sub2api/internal/server/middleware"
	"github.com/Wei-Shaw/sub2api/internal/service"
	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	_ "github.com/lib/pq"
	"github.com/stretchr/testify/require"
)

func TestM75PostgresGateway(t *testing.T) {
	require.True(t, os.Getenv("WHALE_TEST_LOOPBACK") == "1" && os.Getenv("PGPASSWORD") != "")
	home := os.Getenv("M75_HOME")
	require.True(t, filepath.IsAbs(home))
	_, err := os.Lstat(filepath.Join(home, "bridge.flag"))
	require.ErrorIs(t, err, os.ErrNotExist, "no upstream bridge in database tests")
	runM75Gateway(t, m75PostgresDevice)
}

// Match the repository's launcherLoopbackDB fixture. The only inherited
// connection setting is a temporary test password read by lib/pq.
func m75PostgresDB(t *testing.T) *sql.DB {
	t.Helper()
	const host = "postgres://whale_test@127.0.0.1:57483/"
	const opts = "?sslmode=disable&connect_timeout=5"
	admin, err := sql.Open("postgres", host+"postgres"+opts)
	require.NoError(t, err)
	t.Cleanup(func() { _ = admin.Close() })
	name := "m75_test_" + strings.ReplaceAll(uuid.NewString(), "-", "")
	_, err = admin.Exec("CREATE DATABASE " + name)
	require.NoError(t, err)
	// Register only after this process created the unique empty database.
	t.Cleanup(func() {
		_, err := admin.Exec("DROP DATABASE " + name)
		require.NoError(t, err)
	})
	db, err := sql.Open("postgres", host+name+opts)
	require.NoError(t, err)
	t.Cleanup(func() { _ = db.Close() })
	ctx, cancel := context.WithTimeout(context.Background(), 90*time.Second)
	defer cancel()
	require.NoError(t, repository.ApplyMigrations(ctx, db))
	return db
}

func m75PostgresDevice(t *testing.T, cfg *config.Config) m75DeviceProfile {
	db := m75PostgresDB(t)
	client := dbent.NewClient(dbent.Driver(entsql.OpenDB(dialect.Postgres, db)))
	keys := repository.NewAPIKeyRepository(client, db)
	cfg.RunMode = config.RunModeStandard
	cfg.LauncherImage.DeviceIDs = map[int64]struct{}{9: {}}
	svc := service.NewAPIKeyService(keys, repository.NewUserRepository(client, db),
		repository.NewGroupRepository(client, db), repository.NewUserSubscriptionRepository(client),
		repository.NewUserGroupRateRepository(db), nil, cfg)
	tasks := service.NewImageTaskService(nil).WithLauncherRequests(keys.(service.LauncherImageRequestStore))
	var uid int64
	require.NoError(t, db.QueryRow("INSERT INTO users(email,password_hash,balance) VALUES ('m75@example.test','fixture',2) RETURNING id").Scan(&uid))
	_, err := db.Exec("INSERT INTO groups(id,name,platform,is_exclusive,allow_image_generation) VALUES (6,'chat','openai',false,false),(14,'images','openai',false,true)")
	require.NoError(t, err)
	_, err = db.Exec("SELECT setval(pg_get_serial_sequence('api_keys','id'),8,false)")
	require.NoError(t, err)

	// Device 8 shares the same test account but must not receive image access.
	// Device 9 is paired later by the real .NET client via HTTP.
	ctx := context.Background()
	pair, err := svc.StartLauncher()
	require.NoError(t, err)
	require.NoError(t, svc.ApproveLauncher(ctx, uid, pair.Ticket))
	session, err := svc.ExchangeLauncher(ctx, pair.Secret)
	require.NoError(t, err)
	require.NoError(t, svc.SwitchLauncherGroup(ctx, session, 6))
	status, err := svc.LauncherStatus(ctx, session)
	require.NoError(t, err)
	require.True(t, status.KeyID == 8 && status.Enabled && status.Image == nil)
	require.ErrorIs(t, svc.SetLauncherImageEnabled(ctx, session, true), service.ErrLauncherGroup)
	_, err = svc.LauncherImageAccess(ctx, session)
	require.ErrorIs(t, err, service.ErrLauncherGroup)
	require.NoError(t, svc.LogoutLauncher(ctx, session))

	var duplicateChecked, duplicateBlocked atomic.Bool
	var ticket atomic.Pointer[string]
	charges := &m75SyntheticCharges{uid: uid, repo: repository.NewUsageBillingRepository(client, db)}
	return m75DeviceProfile{
		svc: svc, tasks: tasks,
		mount: func(r *gin.Engine, device *APIKeyHandler, images *AsyncImageHandler) {
			r.POST("/api/v1/launcher/start", device.LauncherStart)
			r.POST("/api/v1/launcher/exchange", device.LauncherExchange)
			r.POST("/api/v1/launcher/group", device.LauncherGroup)
			r.POST("/api/v1/launcher/token", device.LauncherToken)
			r.POST("/api/v1/launcher/logout", device.LauncherLogout)
			// Only the website sign-in is simulated. The real consent handlers
			// validate the ticket against a single fixed, synthetic user.
			web := r.Group("/api/v1/user/launcher", func(c *gin.Context) {
				c.Set(string(middleware.ContextKeyUser), middleware.AuthSubject{UserID: uid})
			})
			web.POST("/preview", device.LauncherConsent)
			web.POST("/approve", device.LauncherConsent)
			auth := gin.HandlerFunc(middleware.NewAPIKeyAuthMiddleware(svc, nil, cfg))
			r.POST("/v1/images/edits/local", auth, charges.record, images.SubmitLocal)
			r.POST("/v1/images/generations/local", auth, charges.record, func(c *gin.Context) {
				if !duplicateChecked.CompareAndSwap(false, true) {
					images.SubmitLocal(c)
					return
				}
				// Replay precisely the first submitted UUID and JSON through the
				// router, independently of the launcher's local de-duplication.
				body, err := io.ReadAll(io.LimitReader(c.Request.Body, 65537))
				if err != nil || len(body) > 65536 {
					c.AbortWithStatus(400)
					return
				}
				bearer := launcherBearer(c)
				ticket.Store(&bearer)
				copyReq := c.Request.Clone(c.Request.Context())
				copyReq.Body = io.NopCloser(bytes.NewReader(body))
				c.Request.Body = io.NopCloser(bytes.NewReader(body))
				images.SubmitLocal(c)
				if c.Writer.Status() == http.StatusOK {
					w := httptest.NewRecorder()
					r.ServeHTTP(w, copyReq)
					duplicateBlocked.Store(w.Code == http.StatusConflict && strings.Contains(w.Body.String(), "IMAGE_REQUEST_REPLAY"))
				}
			})
		},
		stats: func(ctx context.Context, counts gin.H) error {
			// Only counters and booleans cross the loopback diagnostics boundary.
			var allocated, claims int
			var linked, live, enabled, revoked bool
			err := db.QueryRowContext(ctx, m75DeviceCounts, uid).Scan(&allocated, &claims, &linked, &live, &enabled, &revoked)
			if err != nil {
				return err
			}
			counts["allocations"], counts["claims"] = allocated, claims
			counts["linked"], counts["live"], counts["enabled"], counts["revoked"] = linked, live, enabled, revoked
			counts["replay_blocked"] = duplicateBlocked.Load()
			if tok := ticket.Load(); tok != nil && !enabled {
				_, err := svc.GatewayCredential(ctx, *tok, "POST", "/v1/images/generations/local")
				counts["old_ticket_rejected"] = err != nil
			}
			return charges.snapshot(ctx, db, counts)
		},
	}
}

// This disposable ledger tests the repository transaction with a fixed,
// synthetic price. Neither production pricing nor provider usage is involved.
type m75SyntheticCharges struct {
	uid     int64
	repo    service.UsageBillingRepository
	replays atomic.Int32
	failed  atomic.Bool
}

func (s *m75SyntheticCharges) record(c *gin.Context) {
	id := c.GetHeader("Idempotency-Key")
	key, ok := middleware.GetAPIKeyFromContext(c)
	c.Next()
	// A 409 replay or rejected request cannot accrue a charge. A successful
	// upstream response is accounted for before the outer TCP fault injector.
	if c.Writer.Status() != http.StatusOK {
		return
	}
	if !ok || key == nil || !key.LauncherImage || key.UserID != s.uid || key.ID == 9 ||
		key.GroupID == nil || *key.GroupID != 14 || !validLauncherRequestID(id) {
		s.failed.Store(true)
		return
	}
	ctx, cancel := context.WithTimeout(context.WithoutCancel(c.Request.Context()), 5*time.Second)
	defer cancel()
	const testCost = 0.01
	cmd := service.UsageBillingCommand{
		RequestID: id, APIKeyID: key.ID, UserID: s.uid, Model: "m75-synthetic",
		MediaType: "image", ImageCount: 1, BillingType: service.BillingTypeBalance,
		BalanceCost: testCost, APIKeyQuotaCost: testCost,
	}
	retry := cmd
	result, err := s.repo.Apply(ctx, &cmd)
	if err != nil || result == nil || !result.Applied || result.NewBalance == nil || result.BalanceOverdrafted {
		s.failed.Store(true)
		return
	}
	result, err = s.repo.Apply(ctx, &retry)
	if err != nil || result == nil || result.Applied || result.NewBalance != nil {
		s.failed.Store(true)
		return
	}
	s.replays.Add(1)
}

func (s *m75SyntheticCharges) snapshot(ctx context.Context, db *sql.DB, counts gin.H) error {
	// Keep NUMERIC values exact. Match UUID and image key, not just row counts.
	var balance, image, chat string
	var rows, matched int
	err := db.QueryRowContext(ctx, `
		SELECT u.balance::text, COALESCE(i.quota_used,0)::text, COALESCE(k.quota_used,0)::text,
		       (SELECT count(*) FROM usage_billing_dedup),
		       (SELECT count(*) FROM usage_billing_dedup b
		        JOIN whale_launcher_image_requests q ON q.request_id::text=b.request_id AND q.api_key_id=b.api_key_id
		        WHERE q.user_id=u.id AND q.api_key_id=i.id)
		FROM users u
		LEFT JOIN whale_launcher_devices d ON d.user_id=u.id AND d.api_key_id=9
		LEFT JOIN api_keys k ON k.id=d.api_key_id AND k.user_id=u.id AND k.group_id=6
		LEFT JOIN api_keys i ON i.id=d.image_api_key_id AND i.user_id=u.id AND i.group_id=14
		WHERE u.id=$1`, s.uid).Scan(&balance, &image, &chat, &rows, &matched)
	if err != nil {
		return err
	}
	counts["synthetic"] = gin.H{"balance": balance, "image_usage": image, "chat_usage": chat,
		"rows": rows, "matched": matched, "duplicates_ignored": s.replays.Load(), "failed": s.failed.Load()}
	return nil
}

const m75DeviceCounts = `
WITH device AS (
	SELECT d.image_enabled, d.revoked_at, d.session_hash, i.id AS image_id,
	       k.status AS chat_status, i.status AS image_status
	FROM whale_launcher_devices d
	JOIN api_keys k ON k.id=d.api_key_id AND k.user_id=d.user_id AND k.group_id=6
	JOIN api_keys i ON i.id=d.image_api_key_id AND i.user_id=d.user_id AND i.group_id=14
	WHERE d.user_id=$1 AND d.api_key_id=9 AND i.id<>k.id
	  AND i.key LIKE 'aw-device:image:%' AND i.expires_at=k.expires_at
)
SELECT (SELECT count(*) FROM api_keys WHERE user_id=$1 AND key LIKE 'aw-device:image:%'),
       (SELECT count(*) FROM whale_launcher_image_requests q JOIN device d ON d.image_id=q.api_key_id WHERE q.user_id=$1),
       EXISTS(SELECT 1 FROM device),
       EXISTS(SELECT 1 FROM device WHERE revoked_at IS NULL AND session_hash IS NOT NULL AND chat_status='active' AND image_status='active'),
       EXISTS(SELECT 1 FROM device WHERE image_enabled),
       EXISTS(SELECT 1 FROM device WHERE revoked_at IS NOT NULL AND session_hash IS NULL AND chat_status='inactive' AND image_status='inactive')`
