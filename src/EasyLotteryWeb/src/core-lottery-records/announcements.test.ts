import { describe, expect, it } from "vitest";
import {
  announcementsPath,
  attemptReasonLabel,
  blockReasonLabel,
  canReconcile,
  canSend,
  chatAnnouncementStatusLabels,
  createRequestGuard,
  sendBody,
  sendConflictLabel,
  templateErrorLabel,
  upsertAttempt,
  withSendConflict,
  type ChatAnnouncementAttempt,
  type ChatAnnouncementInput,
  type ChatAnnouncementPreview
} from "./announcements";

const drawId = "fd366ac8-0dae-4677-a3c6-515b5baf137b";
const input: ChatAnnouncementInput = { platform: "Mock", destinationId: "mock-room", template: "恭喜 {{winner}}" };

function attempt(overrides: Partial<ChatAnnouncementAttempt> = {}): ChatAnnouncementAttempt {
  return {
    attemptId: "a1", drawId, idempotencyKey: `${drawId}:Mock:mock-room:0123456789abcdef`, platform: "Mock",
    destinationId: "mock-room", templateVersion: "0123456789abcdef", text: "恭喜 合成觀眾", status: "succeeded",
    reasonCode: null, reconcileReasonCode: null, providerMessageId: "m1", createdAtUtc: "2026-12-20T10:00:00Z", updatedAtUtc: "2026-12-20T10:00:01Z",
    ...overrides
  };
}

function preview(overrides: Partial<ChatAnnouncementPreview> = {}): ChatAnnouncementPreview {
  return {
    drawId, platform: "Mock", destinationId: "mock-room", winnerDisplayName: "合成觀眾", prizeName: "合成特獎",
    text: "恭喜 合成觀眾", length: 7, maxLength: 200, templateVersion: "0123456789abcdef",
    idempotencyKey: `${drawId}:Mock:mock-room:0123456789abcdef`, previewDigest: "digest-a", errors: [], blockReason: null, existingAttempt: null,
    ...overrides
  };
}

describe("canSend", () => {
  it("allows sending only the exact input that produced a clean preview", () => {
    expect(canSend({ input, previewed: { input: { ...input }, result: preview() }, isSending: false })).toBe(true);
  });

  it("refuses without a preview or input", () => {
    expect(canSend({ input, previewed: null, isSending: false })).toBe(false);
    expect(canSend({ input: null, previewed: { input, result: preview() }, isSending: false })).toBe(false);
  });

  it("refuses when any input changed since the preview", () => {
    const previewed = { input, result: preview() };
    expect(canSend({ input: { ...input, template: "恭喜 {{prize}}" }, previewed, isSending: false })).toBe(false);
    expect(canSend({ input: { ...input, destinationId: "other" }, previewed, isSending: false })).toBe(false);
    expect(canSend({ input: { ...input, platform: "Discord" }, previewed, isSending: false })).toBe(false);
  });

  it("refuses previews with errors, a block reason or an existing attempt", () => {
    expect(canSend({ input, previewed: { input, result: preview({ errors: [{ code: "too_long", token: null }] }) }, isSending: false })).toBe(false);
    expect(canSend({ input, previewed: { input, result: preview({ blockReason: "adapter_not_implemented" }) }, isSending: false })).toBe(false);
    expect(canSend({ input, previewed: { input, result: preview({ existingAttempt: attempt() }) }, isSending: false })).toBe(false);
  });

  it("allows resuming a pending attempt that never reached the adapter", () => {
    const pending = attempt({ status: "pending", providerMessageId: null });
    expect(canSend({ input, previewed: { input, result: preview({ existingAttempt: pending }) }, isSending: false })).toBe(true);
  });

  it("refuses resuming a pending attempt whose stored text differs from the preview", () => {
    const pending = attempt({ status: "pending", providerMessageId: null, text: "恭喜 舊名字" });
    expect(canSend({ input, previewed: { input, result: preview({ existingAttempt: pending }) }, isSending: false })).toBe(false);
  });

  it("stays disabled after a send conflict until a fresh preview replaces it", () => {
    const previewed = { input, result: preview() };
    for (const reason of ["preview_stale", "pending_text_mismatch"]) {
      expect(canSend({ input, previewed: withSendConflict(previewed, reason), isSending: false })).toBe(false);
    }
    expect(canSend({ input, previewed: { input, result: preview({ previewDigest: "digest-b" }) }, isSending: false })).toBe(true);
  });

  it("refuses a preview without a digest, such as one whose text was withheld", () => {
    expect(canSend({ input, previewed: { input, result: preview({ previewDigest: null }) }, isSending: false })).toBe(false);
  });

  it("refuses while a send is in flight", () => {
    expect(canSend({ input, previewed: { input, result: preview() }, isSending: true })).toBe(false);
  });
});

describe("sendBody", () => {
  it("carries the confirmed input and the preview digest, never the rendered text, winner or prize", () => {
    expect(JSON.parse(sendBody({ input, result: preview() }))).toEqual({ ...input, previewDigest: "digest-a" });
  });
});

describe("labels", () => {
  it("has a Chinese label for every status", () => {
    expect(Object.values(chatAnnouncementStatusLabels).every(label => /[一-鿿]/.test(label))).toBe(true);
  });

  it("describes block reasons and keeps unknown codes visible", () => {
    expect(blockReasonLabel("adapter_not_implemented")).toContain("adapter 尚未實作");
    expect(blockReasonLabel("future_reason")).toContain("future_reason");
  });

  it("names the offending variable without echoing private values", () => {
    expect(templateErrorLabel({ code: "unknown_variable", token: "email" })).toBe("不支援的變數 {{email}}");
    expect(templateErrorLabel({ code: "private_identity", token: null })).toBe("公告內容含有參加者的私人識別資料");
    expect(templateErrorLabel({ code: "brand_new", token: null })).toContain("brand_new");
  });

  it("labels attempt reasons and passes through adapter codes", () => {
    expect(attemptReasonLabel("timeout")).toBe("送出逾時");
    expect(attemptReasonLabel("rate_limited")).toContain("rate_limited");
  });

  it("explains a pending text conflict and keeps unknown conflict codes visible", () => {
    expect(sendConflictLabel("pending_text_mismatch")).toContain("內容與這次預覽不同");
    expect(sendConflictLabel("preview_stale")).toContain("重新預覽");
    expect(sendConflictLabel("other_conflict")).toContain("other_conflict");
  });
});

describe("createRequestGuard", () => {
  it("drops a delayed preview response that arrives after Cancel", async () => {
    const guard = createRequestGuard();
    let respond!: (value: ChatAnnouncementPreview) => void;
    const delayed = new Promise<ChatAnnouncementPreview>(resolve => { respond = resolve; });
    let shown: ChatAnnouncementPreview | null = preview();

    const isCurrent = guard.begin();
    const request = delayed.then(result => { if (isCurrent()) shown = result; });
    guard.invalidate();
    shown = null;
    respond(preview({ text: "較晚的預覽" }));
    await request;

    expect(isCurrent()).toBe(false);
    expect(shown).toBeNull();
    expect(canSend({ input, previewed: shown ? { input, result: shown } : null, isSending: false })).toBe(false);
  });

  it("keeps only the newest request current", () => {
    const guard = createRequestGuard();
    const first = guard.begin();
    const second = guard.begin();
    expect(first()).toBe(false);
    expect(second()).toBe(true);
  });
});

describe("attempt helpers", () => {
  it("offers reconcile only for sending and unknown attempts", () => {
    expect(canReconcile(attempt({ status: "unknown" }))).toBe(true);
    expect(canReconcile(attempt({ status: "sending" }))).toBe(true);
    expect(canReconcile(attempt({ status: "succeeded" }))).toBe(false);
    expect(canReconcile(attempt({ status: "failed" }))).toBe(false);
  });

  it("replaces an attempt in place and keeps newest first", () => {
    const older = attempt({ attemptId: "old", createdAtUtc: "2026-12-19T10:00:00Z", status: "unknown" });
    const newer = attempt({ attemptId: "new", createdAtUtc: "2026-12-20T10:00:00Z" });
    const list = upsertAttempt([newer, older], { ...older, status: "succeeded" });
    expect(list.map(item => [item.attemptId, item.status])).toEqual([["new", "succeeded"], ["old", "succeeded"]]);
    expect(upsertAttempt([], newer)).toEqual([newer]);
  });

  it("encodes the draw id in announcement paths", () => {
    expect(announcementsPath("a/b", "/preview")).toBe("/api/lottery-draw-records/a%2Fb/announcements/preview");
  });
});
