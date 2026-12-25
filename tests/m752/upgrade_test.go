//go:build unit

// Test overlay for internal/repository. Exercise the public 253 baseline and
// the embedded 254/255 release migrations on a disposable database only.
package repository

import (
	"context"
	"database/sql"
	"io/fs"
	"os"
	"strings"
	"testing"
	"testing/fstest"
	"time"

	"github.com/Wei-Shaw/sub2api/migrations"
	_ "github.com/lib/pq"
	"github.com/stretchr/testify/require"
)

func TestLauncherUpgradePostgres(t *testing.T) {
	require.Equal(t, "1", os.Getenv("WHALE_TEST_LOOPBACK"))
	require.True(t, os.Getenv("PGPASSWORD") != "")
	const dsn = "postgres://whale_test@127.0.0.1:57483/postgres?sslmode=disable"
	db, err := sql.Open("postgres", dsn)
	require.NoError(t, err)
	defer db.Close()
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	var pristine bool
	require.NoError(t, db.QueryRowContext(ctx, `SELECT to_regclass('public.schema_migrations') IS NULL
	    AND current_user='whale_test' AND current_setting('listen_addresses')='127.0.0.1'`).Scan(&pristine))
	require.True(t, pristine)
	names, err := fs.Glob(migrations.FS, "*.sql")
	require.NoError(t, err)
	base := fstest.MapFS{}
	var pending []string
	for _, name := range names {
		if name >= "254_" {
			pending = append(pending, name)
			continue
		}
		content, err := fs.ReadFile(migrations.FS, name)
		require.NoError(t, err)
		base[name] = &fstest.MapFile{Data: content}
	}
	require.Equal(t, []string{"254_whale_launcher_images.sql", "255_whale_launcher_image_requests.sql"}, pending)
	require.NoError(t, applyMigrationsFS(ctx, db, base))
	var checksum string
	require.NoError(t, db.QueryRowContext(ctx, "SELECT checksum FROM schema_migrations WHERE filename='253_whale_launcher_devices.sql'").Scan(&checksum))
	require.Equal(t, "5fe6452071842950a35f46571a632fc0b9e04a628f58d37df115ddf603960059", checksum)
	var user, chat, image int64
	require.NoError(t, db.QueryRowContext(ctx, "INSERT INTO users(email,password_hash,balance) VALUES('upgrade@example.test','test',8.00) RETURNING id").Scan(&user))
	addChat := func(n string) int64 {
		var key int64
		require.NoError(t, db.QueryRowContext(ctx, "INSERT INTO api_keys(user_id,key,name) VALUES($1,$2,'device') RETURNING id", user, "aw-device:"+strings.Repeat(n, 64)).Scan(&key))
		_, err := db.ExecContext(ctx, "INSERT INTO whale_launcher_devices(id,user_id,api_key_id,token_version,session_hash,exchange_until,expires_at) VALUES($1,$2,$3,0,$4,now(),now()+interval '1 day')", strings.Repeat(n, 64), user, key, strings.Repeat(n+"a", 32))
		require.NoError(t, err)
		return key
	}
	chat = addChat("b")
	require.NoError(t, ApplyMigrations(ctx, db))
	require.NoError(t, ApplyMigrations(ctx, db))
	var ok bool
	require.NoError(t, db.QueryRowContext(ctx, "SELECT image_api_key_id IS NULL AND NOT image_enabled AND image_epoch=0 AND session_hash=$2 FROM whale_launcher_devices WHERE api_key_id=$1", chat, strings.Repeat("ba", 32)).Scan(&ok))
	require.True(t, ok)
	_, err = db.ExecContext(ctx, "UPDATE whale_launcher_devices SET image_api_key_id=api_key_id WHERE api_key_id=$1", chat)
	require.Error(t, err)
	require.NoError(t, db.QueryRowContext(ctx, "INSERT INTO api_keys(user_id,key,name) VALUES($1,$2,'image') RETURNING id", user, "aw-device:image:"+strings.Repeat("e", 64)).Scan(&image))
	_, err = db.ExecContext(ctx, "UPDATE whale_launcher_devices SET image_api_key_id=$1,image_enabled=true,image_epoch=1 WHERE api_key_id=$2", image, chat)
	require.NoError(t, err)
	_, err = db.ExecContext(ctx, "INSERT INTO whale_launcher_image_requests(user_id,api_key_id,request_id,request_digest,task_id) VALUES($1,$2,'8222ed64-1932-4c45-a25e-ec04debdcd2d',$3,'imgtask_rehearsal')", user, image, strings.Repeat("c", 64))
	require.NoError(t, err)
	// Emulate the authorized off action, then run the old migration set and
	// old column list. Do not drop any production tables or reverse billing.
	_, err = db.ExecContext(ctx, "UPDATE whale_launcher_devices SET image_enabled=false,image_epoch=image_epoch+1 WHERE api_key_id=$1", chat)
	require.NoError(t, err)
	require.NoError(t, applyMigrationsFS(ctx, db, base))
	other := addChat("c")
	_, err = db.ExecContext(ctx, "UPDATE whale_launcher_devices SET last_used_at=now() WHERE api_key_id=$1", chat)
	require.NoError(t, err)
	require.NoError(t, ApplyMigrations(ctx, db))
	require.NoError(t, db.QueryRowContext(ctx, "SELECT COUNT(*)=2 AND bool_and(NOT image_enabled) AND MAX(image_epoch)=2 AND MAX(image_api_key_id)=$3 FROM whale_launcher_devices WHERE api_key_id IN ($1,$2)", chat, other, image).Scan(&ok))
	require.True(t, ok)
	require.NoError(t, db.QueryRowContext(ctx, "SELECT COUNT(*)=1 FROM whale_launcher_image_requests WHERE api_key_id=$1", image).Scan(&ok))
	require.True(t, ok)
	require.NoError(t, db.QueryRowContext(ctx, "SELECT balance=8.00 FROM users WHERE id=$1", user).Scan(&ok))
	require.True(t, ok)
}
