export type ChatAnnouncementPlatform = "YouTube" | "Twitch" | "Discord" | "Mock";

export type ChatAnnouncementBlockReason =
  | "adapter_not_implemented"
  | "destination_missing"
  | "connection_not_verified"
  | "permission_missing";

export type ChatAnnouncementStatus = "pending" | "sending" | "succeeded" | "failed" | "unknown";

export interface ChatAnnouncementDestination {
  platform: ChatAnnouncementPlatform;
  destinationId: string;
  maxLength: number;
  allowsLineBreaks: boolean;
  blockReason: ChatAnnouncementBlockReason | null;
}

export interface ChatAnnouncementDestinationsResponse {
  destinations: ChatAnnouncementDestination[];
  variables: string[];
  defaultTemplate: string;
}

export interface ChatAnnouncementTemplateError {
  code: string;
  token: string | null;
}

export interface ChatAnnouncementAttempt {
  attemptId: string;
  drawId: string;
  idempotencyKey: string;
  platform: ChatAnnouncementPlatform;
  destinationId: string;
  templateVersion: string;
  text: string;
  status: ChatAnnouncementStatus;
  reasonCode: string | null;
  reconcileReasonCode: string | null;
  providerMessageId: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface ChatAnnouncementInput {
  platform: ChatAnnouncementPlatform;
  destinationId: string;
  template: string;
}

export interface ChatAnnouncementPreview {
  drawId: string;
  platform: ChatAnnouncementPlatform;
  destinationId: string;
  winnerDisplayName: string;
  prizeName: string;
  /** Null when the text holds a private identity or a credential; the server never shows it back. */
  text: string | null;
  length: number;
  maxLength: number;
  templateVersion: string;
  idempotencyKey: string;
  /** Binds the send to this exact preview; null when the preview has errors. */
  previewDigest: string | null;
  errors: ChatAnnouncementTemplateError[];
  blockReason: ChatAnnouncementBlockReason | null;
  existingAttempt: ChatAnnouncementAttempt | null;
}

export interface PreviewedChatAnnouncement {
  input: ChatAnnouncementInput;
  result: ChatAnnouncementPreview;
  /** Set by a 409 send conflict; only a fresh preview clears it. */
  conflictReason?: string;
}

export interface ChatAnnouncementSendState {
  input: ChatAnnouncementInput | null;
  previewed: PreviewedChatAnnouncement | null;
  isSending: boolean;
}

export const chatAnnouncementStatusLabels: Record<ChatAnnouncementStatus, string> = {
  pending: "等待送出",
  sending: "送出中",
  succeeded: "已送出",
  failed: "送出失敗",
  unknown: "結果不明，請對帳"
};

export const chatAnnouncementBlockReasonLabels: Record<ChatAnnouncementBlockReason, string> = {
  adapter_not_implemented: "此平台的聊天室公告 adapter 尚未實作",
  destination_missing: "尚未設定聊天室目的地",
  connection_not_verified: "平台連線尚未驗證",
  permission_missing: "平台帳號沒有在此聊天室發言的權限"
};

const templateErrorLabels: Record<string, (token: string | null) => string> = {
  unknown_variable: token => `不支援的變數 {{${token ?? "?"}}}`,
  malformed_placeholder: () => "變數格式錯誤，請使用 {{變數}}",
  empty_text: () => "公告內容不可為空白",
  too_long: () => "公告內容超過平台長度上限",
  line_break_not_allowed: () => "此平台的聊天室不允許換行",
  control_character: () => "公告內容含有不允許的控制字元",
  private_identity: () => "公告內容含有參加者的私人識別資料",
  credential: () => "公告內容含有平台憑證"
};

const attemptReasonLabels: Record<string, string> = {
  timeout: "送出逾時",
  adapter_error: "平台 adapter 發生錯誤",
  mock_rejected: "Mock 平台拒絕訊息",
  reconcile_unresolved: "對帳仍無法確認結果"
};

const sendConflictLabels: Record<string, string> = {
  pending_text_mismatch: "這則公告已有一筆尚未送出的紀錄，但內容與這次預覽不同，因此沒有送出。請確認抽獎資料，或修改模板後重新預覽。",
  preview_stale: "抽獎資料或設定在預覽後有變更，公告沒有送出。請重新預覽，確認內容後再送出。"
};

export const chatAnnouncementVariableHints: Record<string, string> = {
  winner: "得獎者名稱",
  prize: "獎項名稱",
  entryCount: "抽獎當下合格籤數"
};

export function blockReasonLabel(reason: string): string {
  return chatAnnouncementBlockReasonLabels[reason as ChatAnnouncementBlockReason] ?? `無法送出（${reason}）`;
}

export function templateErrorLabel(error: ChatAnnouncementTemplateError): string {
  return templateErrorLabels[error.code]?.(error.token) ?? `公告內容無法使用（${error.code}）`;
}

export function attemptReasonLabel(reasonCode: string): string {
  return attemptReasonLabels[reasonCode] ?? `平台回應：${reasonCode}`;
}

export function sendConflictLabel(reason: string): string {
  return sendConflictLabels[reason] ?? `無法送出（${reason}）`;
}

export function canReconcile(attempt: ChatAnnouncementAttempt): boolean {
  return attempt.status === "sending" || attempt.status === "unknown";
}

export function sameChatAnnouncementInput(left: ChatAnnouncementInput, right: ChatAnnouncementInput): boolean {
  return left.platform === right.platform && left.destinationId === right.destinationId && left.template === right.template;
}

export function canSend(state: ChatAnnouncementSendState): boolean {
  const { input, previewed, isSending } = state;
  if (isSending || !input || !previewed) return false;
  if (previewed.conflictReason || !sameChatAnnouncementInput(input, previewed.input)) return false;
  const { result } = previewed;
  // A pending attempt never reached the adapter, so the server lets the next send claim it, but only with the
  // exact text this preview shows.
  return result.errors.length === 0 && result.blockReason === null && result.previewDigest !== null
    && (result.existingAttempt === null
      || (result.existingAttempt.status === "pending" && result.existingAttempt.text === result.text));
}

/** The send request: what the host chose plus the digest of what they saw. The server re-renders everything else. */
export function sendBody(previewed: PreviewedChatAnnouncement): string {
  return JSON.stringify({ ...previewed.input, previewDigest: previewed.result.previewDigest });
}

export function withSendConflict(previewed: PreviewedChatAnnouncement, conflictReason: string): PreviewedChatAnnouncement {
  return { ...previewed, conflictReason };
}

/** Only the newest begin() stays current; invalidate() (Cancel) makes every outstanding request stale. */
export function createRequestGuard(): { begin(): () => boolean; invalidate(): void } {
  let latest = 0;
  return {
    begin() {
      const ticket = ++latest;
      return () => ticket === latest;
    },
    invalidate() {
      latest += 1;
    }
  };
}

export function upsertAttempt(attempts: readonly ChatAnnouncementAttempt[], attempt: ChatAnnouncementAttempt): ChatAnnouncementAttempt[] {
  const rest = attempts.filter(item => item.attemptId !== attempt.attemptId);
  return [attempt, ...rest].sort((left, right) => right.createdAtUtc.localeCompare(left.createdAtUtc));
}

export function announcementsPath(drawId: string, suffix = ""): string {
  return `/api/lottery-draw-records/${encodeURIComponent(drawId)}/announcements${suffix}`;
}
