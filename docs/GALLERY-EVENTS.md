# 週報特刊資料契約

## 相容性與上線

依 [DBA 作業流程](DATABASE-MIGRATION-RUNBOOK.md) 審閱及執行 [增量 migration](../db/migrations/20261215_01_gallery_events.sql)。確認 `GALLERY_ALBUMS.EVENT_CONTENT` 為允許 NULL 的 JSON，`HOME_EVENT_CAROUSELS.CUSTOM_FIELDS` 預設為 15。比對週報、圖片、推薦筆數和既有內文後才發布 API，再由 Web dev 驗收。回退應用時保留新增欄位和已寫入內容。

## 管理端

- 管理者沿用原週報新增／更新 API。舊請求未傳 `eventContent` 時保留現有版本。特刊存成獨立 JSON，日期為台灣當地時間。原 `DETAIL_CONTENT` 持續保存段落。舊請求未傳特刊且送出空段落陣列時保留原文，避免早期排序流程誤清空。新版可明確清空一般週報內文。
- 版本 1 有 `enabled`、`theme`、`headline`、`location`、`capacity`、`startsAt`、`actionLabel`、`actionUrl` 及 `blocks`。主題可用 dream、christmas、rose、night、gold。每個區塊有穩定 ID、類型、標題與有順序的項目，支援 rules、prizes、bonus、text。項目含 ID、標籤與文字。
- `onHome` 略過或為 null 時保留推薦設定。true 會啟用已有推薦或建立一筆跟隨週報的推薦，false 停用該週報全部推薦。推薦、內容、相片關聯在同一筆交易儲存。首頁設定的 `customFields` 以 1、2、4、8 分別控制標題、摘要、期間、圖片的覆寫，0 表示全部同步。原有輪播保留舊值。
- `PUT /api/admin/gallery-albums/order` 要求管理者提供完整 `ids` 陣列。鎖定清單並比對集合與筆數，清單衝突回傳 `GALLERY_ORDER_CONFLICT`。交易只更新排序和異動資訊。

## 公開端

列表回傳 `photoCount` 與 `eventStatus`，單筆另含公開的 `eventContent` 及相片。一般週報保留舊 `details`。特刊的 `details` 由公開區塊與外部連結產生，供舊版 Web 顯示。新版 Web 優先使用 `eventContent`。保留在編輯器的原文及空白區塊不會公開。首頁只列出已啟用且對應公開週報的項目。時間點以 +08:00 回傳，活動階段為 scheduled、upcoming、live、ended，另含伺服器時間與下次切換時間。

外部連結只檢查 HTTPS 格式，不存報名狀態、收件期間或人數。活動結束後，連結仍依原設定顯示。外部表單是否收件由該服務管理。
