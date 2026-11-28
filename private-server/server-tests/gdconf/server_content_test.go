package gdconf

import (
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestServerContentCacheReloadsAndSeparatesPaths(t *testing.T) {
	root := t.TempDir()
	data := filepath.Join(root, "data")
	resource := filepath.Join(root, "resources")
	var revision int64
	write := func(path, body string) {
		t.Helper()
		if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(path, []byte(body), 0600); err != nil {
			t.Fatal(err)
		}
		revision++
		stamp := time.Unix(1700000000+revision, 0)
		if err := os.Chtimes(path, stamp, stamp); err != nil {
			t.Fatal(err)
		}
	}
	activityPath := filepath.Join(resource, "Excel", "Activity.json")
	write(activityPath, `{"Activity":{"Datas":[{"ID":101}]}}`)
	doc := `{"activities":[{"activityId":101,"enabled":true,"startTime":100,"endTime":200}]}`
	write(filepath.Join(data, "ServerContent.json"), doc)
	first, err := LoadServerContent(data, resource)
	if err != nil {
		t.Fatal(err)
	}
	second, err := LoadServerContent(data, resource)
	if err != nil || first != second {
		t.Fatal("unchanged configuration was not reused")
	}
	// Expiry is computed at call time even though the validated snapshot is cached.
	open, _ := second.ActivityIDs(100)
	expired, _ := second.ActivityIDs(200)
	if len(open) != 1 || len(expired) != 0 {
		t.Fatal("cached content froze activity time")
	}
	// Same content path with a different ResourcePath must be validated independently.
	otherResource := filepath.Join(root, "other-resource")
	write(filepath.Join(otherResource, "Excel", "Activity.json"), `{"Activity":{"Datas":[{"ID":202}]}}`)
	if got, err := LoadServerContent(data, otherResource); err == nil || got != nil {
		t.Fatal("resource paths shared a validation result")
	}
	// Same resource path with a different DataPath must not inherit another publication.
	otherData := filepath.Join(root, "other-data")
	write(filepath.Join(otherData, "ServerContent.json"), `{"notices":[],"activities":[]}`)
	other, err := LoadServerContent(otherData, resource)
	if err != nil || len(other.Activities) != 0 {
		t.Fatal("data paths shared content")
	}
	// A same-size activity table replacement with a different mtime must invalidate.
	write(activityPath, `{"Activity":{"Datas":[{"ID":202}]}}`)
	if got, err := LoadServerContent(data, resource); err == nil || got != nil {
		t.Fatal("invalid replacement retained previously open activity")
	}
	if got, err := LoadServerContent(data, resource); err == nil || got != nil {
		t.Fatal("cached error returned prior valid content")
	}
	write(activityPath, `{"Activity":{"Datas":[{"ID":101}]}}`)
	restored, err := LoadServerContent(data, resource)
	if err != nil || len(restored.Activities) != 1 {
		t.Fatal("fixed activity configuration was not reloaded")
	}
	// Bad JSON must replace the cached valid result with an error, and recover on edit.
	write(filepath.Join(data, "ServerContent.json"), `invalid`)
	if got, err := LoadServerContent(data, resource); err == nil || got != nil {
		t.Fatal("malformed publication retained old content")
	}
	write(filepath.Join(data, "ServerContent.json"), doc)
	if _, err := LoadServerContent(data, resource); err != nil {
		t.Fatal(err)
	}
}

func TestServerContentPublicationAndWindows(t *testing.T) {
	root := t.TempDir()
	resources := filepath.Join(root, "Resource")
	dataPath := filepath.Join(root, "data")
	if err := os.MkdirAll(filepath.Join(resources, "Excel"), 0755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(resources, "Excel", "Activity.json"), []byte(`{"Activity":{"Datas":[{"ID":101,"ActivityID":999}]}}`), 0600); err != nil {
		t.Fatal(err)
	}
	document := []byte(`{"notices":[{"noticeId":2,"type":2,"title":"second","orderId":2,"startTime":100,"endTime":200,"imageUrl":"https://example.invalid/banner.png","jumpType":2,"jumpValue":"ActivityList:101","afterLoginPopup":true},{"noticeId":1,"type":1,"title":"first","orderId":1,"startTime":100,"endTime":200,"content":[{"orderId":1,"text":"Synthetic"}]}],"activities":[{"activityId":101,"enabled":true,"startTime":100,"endTime":200}]}`)
	if err := PublishServerContent(dataPath, resources, document); err != nil {
		t.Fatal(err)
	}
	content, err := LoadServerContent(dataPath, resources)
	if err != nil {
		t.Fatal(err)
	}
	for _, now := range []int64{99, 200, 201} {
		if len(content.ActiveNotices(now)) != 0 {
			t.Fatalf("notice visible at %d", now)
		}
		open, closed := content.ActivityIDs(now)
		if len(open) != 0 || len(closed) != 1 {
			t.Fatalf("activity state at %d: %v/%v", now, open, closed)
		}
	}
	notices := content.ActiveNotices(100)
	if len(notices) != 2 || notices[0].NoticeId != 1 || notices[1].JumpValue != "ActivityList:101" || !notices[1].AfterLoginPopup {
		t.Fatal("notice sorting or banner fields lost")
	}
	open, closed := content.ActivityIDs(199)
	if len(open) != 1 || open[0] != 101 || len(closed) != 0 {
		t.Fatal("active window missing")
	}
	for _, bad := range []string{
		`{"activities":[{"activityId":999,"enabled":true}]}`,
		`{"activities":[{"activityId":101,"endTime":100,"startTime":100}]}`,
		`{"notices":[{"noticeId":1,"title":"a"},{"noticeId":1,"title":"b"}]}`,
		`{"activities":[{"activityId":101},{"activityId":101}]}`,
		`{"notices":[{"noticeId":1,"title":"a","endTime":-1}]}`,
		`{"notcies":[]}`, `{} {}`,
	} {
		if err := PublishServerContent(dataPath, resources, []byte(bad)); err == nil {
			t.Fatalf("accepted %s", bad)
		}
		actual, _ := os.ReadFile(filepath.Join(dataPath, "ServerContent.json"))
		if string(actual) != string(document) {
			t.Fatal("invalid publication replaced valid content")
		}
	}
	if err := PublishServerContent(dataPath, resources, []byte(`{"notices":[],"activities":[]}`)); err != nil {
		t.Fatal(err)
	}
	cleared, err := LoadServerContent(dataPath, resources)
	if err != nil || len(cleared.Notices) != 0 || len(cleared.Activities) != 0 {
		t.Fatal("empty publication not applied")
	}
}

func TestServerContentLegacyFallbackAndNoStaleData(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "NoticeList.json"), []byte(`[{"noticeId":7,"title":"legacy","startTime":10,"endTime":20,"type":2,"refreshRedPoint":true}]`), 0600); err != nil {
		t.Fatal(err)
	}
	content, err := LoadServerContent(root, root)
	if err != nil {
		t.Fatal(err)
	}
	if len(content.ActiveNotices(15)) != 1 || len(content.ActiveNotices(20)) != 0 {
		t.Fatal("legacy expiry ignored")
	}
	if err := os.WriteFile(filepath.Join(root, "ServerContent.json"), []byte(`broken`), 0600); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadServerContent(root, root); err == nil {
		t.Fatal("invalid current file silently reused legacy content")
	}
}
