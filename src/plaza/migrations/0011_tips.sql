CREATE TABLE tips (
 id TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id),
 kind TEXT NOT NULL CHECK(kind IN ('pitfall','trick')), text TEXT NOT NULL, targets TEXT NOT NULL,
 game_version TEXT NOT NULL, confirmed_at TEXT NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
 fixed INTEGER NOT NULL DEFAULT 0, status TEXT NOT NULL DEFAULT 'visible' CHECK(status IN ('visible','hidden','deleted')),
 likes INTEGER NOT NULL DEFAULT 0, favorites INTEGER NOT NULL DEFAULT 0, outdated INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX tips_author ON tips(user_id,created_at DESC);
CREATE INDEX tips_new ON tips(status,created_at DESC,id DESC);
CREATE INDEX tips_useful ON tips(status,(NOT (fixed OR outdated>=3)) DESC,likes DESC,confirmed_at DESC,id DESC);
CREATE TABLE tip_usage (
 user_id TEXT PRIMARY KEY REFERENCES users(id), day TEXT NOT NULL, count INTEGER NOT NULL, last_at TEXT NOT NULL
);
CREATE TRIGGER tip_published AFTER INSERT ON tips BEGIN
 INSERT INTO tip_usage VALUES(NEW.user_id,date(NEW.created_at,'+8 hours'),1,NEW.created_at)
 ON CONFLICT(user_id) DO UPDATE SET count=CASE WHEN day=excluded.day THEN count+1 ELSE 1 END,
 day=excluded.day,last_at=excluded.last_at;
END;
CREATE TABLE tip_likes (
 tip_id TEXT NOT NULL REFERENCES tips(id) ON DELETE CASCADE, user_id TEXT NOT NULL REFERENCES users(id),
 created_at TEXT NOT NULL, PRIMARY KEY(tip_id,user_id)
);
CREATE INDEX tip_likes_user ON tip_likes(user_id,created_at DESC,tip_id DESC);
CREATE TRIGGER tip_likes_added AFTER INSERT ON tip_likes BEGIN
 UPDATE tips SET likes=likes+1 WHERE id=NEW.tip_id;
END;
CREATE TRIGGER tip_likes_removed AFTER DELETE ON tip_likes BEGIN
 UPDATE tips SET likes=likes-1 WHERE id=OLD.tip_id;
END;
CREATE TABLE tip_favorites (
 tip_id TEXT NOT NULL REFERENCES tips(id) ON DELETE CASCADE, user_id TEXT NOT NULL REFERENCES users(id),
 created_at TEXT NOT NULL, PRIMARY KEY(tip_id,user_id)
);
CREATE INDEX tip_favorites_user ON tip_favorites(user_id,created_at DESC,tip_id DESC);
CREATE TRIGGER tip_favorites_added AFTER INSERT ON tip_favorites BEGIN
 UPDATE tips SET favorites=favorites+1 WHERE id=NEW.tip_id;
END;
CREATE TRIGGER tip_favorites_removed AFTER DELETE ON tip_favorites BEGIN
 UPDATE tips SET favorites=favorites-1 WHERE id=OLD.tip_id;
END;
CREATE TABLE tip_outdated (
 tip_id TEXT NOT NULL REFERENCES tips(id) ON DELETE CASCADE, user_id TEXT NOT NULL REFERENCES users(id),
 created_at TEXT NOT NULL, PRIMARY KEY(tip_id,user_id)
);
CREATE INDEX tip_outdated_user ON tip_outdated(user_id,created_at DESC,tip_id DESC);
CREATE TRIGGER tip_outdated_added AFTER INSERT ON tip_outdated BEGIN
 UPDATE tips SET outdated=outdated+1 WHERE id=NEW.tip_id;
END;
CREATE TRIGGER tip_outdated_removed AFTER DELETE ON tip_outdated BEGIN
 UPDATE tips SET outdated=outdated-1 WHERE id=OLD.tip_id;
END;

CREATE TABLE cloud_tips (
 user_id TEXT NOT NULL REFERENCES users(id), id TEXT NOT NULL, data TEXT,
 updated_at TEXT NOT NULL, deleted INTEGER NOT NULL, changed_at TEXT NOT NULL,
 PRIMARY KEY(user_id, id)
);
CREATE INDEX cloud_tips_changes ON cloud_tips(user_id, changed_at);
CREATE TRIGGER cloud_tips_insert_limit BEFORE INSERT ON cloud_tips
 WHEN NEW.deleted=0 AND NOT EXISTS(SELECT 1 FROM cloud_tips WHERE user_id=NEW.user_id AND id=NEW.id AND deleted=0)
 AND (SELECT COUNT(*) FROM cloud_tips WHERE user_id=NEW.user_id AND deleted=0)>=1000
 BEGIN SELECT RAISE(ABORT, 'cloud_tips_too_many'); END;
CREATE TRIGGER cloud_tips_update_limit BEFORE UPDATE ON cloud_tips
 WHEN OLD.deleted=1 AND NEW.deleted=0
 AND (SELECT COUNT(*) FROM cloud_tips WHERE user_id=NEW.user_id AND deleted=0)>=1000
 BEGIN SELECT RAISE(ABORT, 'cloud_tips_too_many'); END;

/* 同个账号的并发同步按事务顺序取游标，迁移时从已有云数据接续。 */
CREATE TABLE sync_clocks (user_id TEXT PRIMARY KEY REFERENCES users(id), at TEXT NOT NULL);
INSERT INTO sync_clocks SELECT user_id,MAX(changed_at) FROM (
 SELECT user_id,changed_at FROM cloud_lineups UNION ALL SELECT user_id,changed_at FROM cloud_prefs
) GROUP BY user_id;

DROP TRIGGER rating_reports_removed;
DROP TRIGGER comment_reports_removed;
DROP TRIGGER post_reports_removed;
DROP TRIGGER report_added;
DROP TRIGGER report_updated;
CREATE TABLE reports_new (
 target_kind TEXT NOT NULL CHECK(target_kind IN ('post','comment','rating','tip')), target_id TEXT NOT NULL,
 user_id TEXT NOT NULL REFERENCES users(id), reason TEXT NOT NULL, detail TEXT NOT NULL DEFAULT '',
 created_at TEXT NOT NULL, resolved_at TEXT,
 PRIMARY KEY(target_kind, target_id, user_id)
);
INSERT INTO reports_new SELECT * FROM reports;
DROP TABLE reports;
ALTER TABLE reports_new RENAME TO reports;
CREATE TRIGGER report_added AFTER INSERT ON reports BEGIN
 INSERT INTO report_usage VALUES(NEW.user_id,date(NEW.created_at,'+8 hours'),1)
 ON CONFLICT(user_id,day) DO UPDATE SET count=count+1;
END;
CREATE TRIGGER report_updated AFTER UPDATE OF reason,detail,created_at ON reports BEGIN
 INSERT INTO report_usage VALUES(NEW.user_id,date(NEW.created_at,'+8 hours'),1)
 ON CONFLICT(user_id,day) DO UPDATE SET count=count+1;
END;
CREATE TRIGGER rating_reports_removed AFTER DELETE ON ratings BEGIN
 DELETE FROM reports WHERE target_kind='rating' AND target_id=OLD.id;
END;
CREATE TRIGGER comment_reports_removed AFTER DELETE ON comments BEGIN
 DELETE FROM reports WHERE target_kind='comment' AND target_id=OLD.id;
END;
CREATE TRIGGER post_reports_removed AFTER DELETE ON posts BEGIN
 DELETE FROM reports WHERE target_kind='post' AND target_id=OLD.id;
END;

/* 旧消息表的两个帖子字段要求非空；Tip 消息留空，并用独立的 tip_id 与摘要。 */
ALTER TABLE notices ADD COLUMN tip_id TEXT;
ALTER TABLE notices ADD COLUMN tip_text TEXT;
CREATE INDEX notices_tip ON notices(tip_id) WHERE tip_id IS NOT NULL;
CREATE UNIQUE INDEX notices_unread_tip_like ON notices(user_id,tip_id) WHERE kind='tip_like' AND read=0;
CREATE TRIGGER notice_tip_like_added AFTER INSERT ON tip_likes BEGIN
 INSERT OR IGNORE INTO notices(id,user_id,kind,post_id,post_name,tip_id,tip_text,created_at)
 SELECT lower(hex(randomblob(16))),user_id,'tip_like','','',id,substr(text,1,60),NEW.created_at
 FROM tips WHERE id=NEW.tip_id AND user_id<>NEW.user_id;
 INSERT INTO notice_actors(notice_id,user_id,created_at)
 SELECT id,NEW.user_id,NEW.created_at FROM notices WHERE tip_id=NEW.tip_id AND kind='tip_like'
 AND read=0 AND user_id<>NEW.user_id;
END;
CREATE TRIGGER notice_tip_like_removed AFTER DELETE ON tip_likes BEGIN
 DELETE FROM notice_actors WHERE user_id=OLD.user_id AND notice_id IN
 (SELECT id FROM notices WHERE tip_id=OLD.tip_id AND kind='tip_like' AND read=0);
END;
CREATE TRIGGER notice_tip_favorite_added AFTER INSERT ON tip_favorites BEGIN
 INSERT OR IGNORE INTO notices(id,user_id,kind,post_id,post_name,tip_id,tip_text,created_at)
 SELECT lower(hex(randomblob(16))),user_id,'tip_favorite','','',id,substr(text,1,60),NEW.created_at
 FROM tips WHERE id=NEW.tip_id AND user_id<>NEW.user_id;
 INSERT INTO notice_actors(notice_id,user_id,created_at)
 SELECT id,NEW.user_id,NEW.created_at FROM notices WHERE tip_id=NEW.tip_id AND kind='tip_favorite'
 AND read=0 AND user_id<>NEW.user_id AND NOT EXISTS(SELECT 1 FROM notice_actors WHERE notice_id=notices.id);
END;
CREATE TRIGGER notice_tip_favorite_removed AFTER DELETE ON tip_favorites BEGIN
 DELETE FROM notice_actors WHERE user_id=OLD.user_id AND notice_id IN
 (SELECT id FROM notices WHERE tip_id=OLD.tip_id AND kind='tip_favorite' AND read=0);
END;
CREATE TRIGGER tip_hidden AFTER UPDATE OF status ON tips WHEN OLD.status='visible' AND NEW.status='hidden' BEGIN
 INSERT INTO notices(id,user_id,kind,post_id,post_name,tip_id,tip_text,created_at)
 VALUES(lower(hex(randomblob(16))),NEW.user_id,'tip_hidden','','',NEW.id,substr(NEW.text,1,60),strftime('%Y-%m-%dT%H:%M:%fZ','now'));
END;
CREATE TRIGGER tip_deleted AFTER UPDATE OF status ON tips WHEN NEW.status='deleted' BEGIN
 DELETE FROM tip_likes WHERE tip_id=NEW.id;
 DELETE FROM tip_favorites WHERE tip_id=NEW.id;
 DELETE FROM tip_outdated WHERE tip_id=NEW.id;
 DELETE FROM reports WHERE target_kind='tip' AND target_id=NEW.id;
 DELETE FROM notices WHERE tip_id=NEW.id AND kind IN ('tip_like','tip_favorite');
END;
CREATE TRIGGER tip_removed AFTER DELETE ON tips BEGIN
 DELETE FROM reports WHERE target_kind='tip' AND target_id=OLD.id;
 DELETE FROM notices WHERE tip_id=OLD.id AND kind IN ('tip_like','tip_favorite','tip_hidden');
END;
UPDATE stats_cache SET data=NULL,updated_at=0 WHERE id=1;
