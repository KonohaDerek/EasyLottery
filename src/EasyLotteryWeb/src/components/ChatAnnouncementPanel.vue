<script setup lang="ts">
import { computed, ref, watch } from "vue";
import { ApiError, apiRequest } from "../api/client";
import {
  announcementsPath,
  attemptReasonLabel,
  blockReasonLabel,
  canReconcile,
  canSend,
  chatAnnouncementStatusLabels,
  chatAnnouncementVariableHints,
  createRequestGuard,
  sameChatAnnouncementInput,
  sendBody,
  sendConflictLabel,
  templateErrorLabel,
  upsertAttempt,
  withSendConflict,
  type ChatAnnouncementAttempt,
  type ChatAnnouncementDestination,
  type ChatAnnouncementDestinationsResponse,
  type ChatAnnouncementInput,
  type ChatAnnouncementPreview,
  type ChatAnnouncementTemplateError,
  type PreviewedChatAnnouncement
} from "../core-lottery-records/announcements";

const props = defineProps<{ drawId: string }>();

const destinations = ref<ChatAnnouncementDestination[]>([]);
const variables = ref<string[]>([]);
const selectedIndex = ref(-1);
const template = ref("");
const attempts = ref<ChatAnnouncementAttempt[]>([]);
const isLoading = ref(true);
const loadError = ref("");
const previewed = ref<PreviewedChatAnnouncement | null>(null);
const isPreviewing = ref(false);
const isSending = ref(false);
const reconcilingId = ref<string | null>(null);
const actionError = ref("");
const statusMessage = ref("");
let version = 0;
const previewRequests = createRequestGuard();

const selectedDestination = computed(() => destinations.value[selectedIndex.value] ?? null);
const input = computed<ChatAnnouncementInput | null>(() => selectedDestination.value
  ? { platform: selectedDestination.value.platform, destinationId: selectedDestination.value.destinationId, template: template.value }
  : null);
const sendEnabled = computed(() => canSend({ input: input.value, previewed: previewed.value, isSending: isSending.value }));
const isPreviewStale = computed(() => !!previewed.value && !!input.value && !sameChatAnnouncementInput(input.value, previewed.value.input));

function accessMessage(error: unknown, fallback: string): string {
  if (error instanceof ApiError && error.status === 401) return "管理員登入已逾期，請重新登入後再操作聊天室公告。";
  if (error instanceof ApiError && error.status === 403) return "目前的登入權限不足以操作聊天室公告。";
  if (error instanceof ApiError && error.status === 404) return "此抽獎紀錄尚未保存，無法使用聊天室公告。";
  return fallback;
}

function errorDetails(error: unknown): { blockReason?: unknown; conflictReason?: unknown; errors?: unknown } {
  return error instanceof ApiError && error.details && typeof error.details === "object" ? error.details as Record<string, unknown> : {};
}

function destinationLabel(destination: ChatAnnouncementDestination): string {
  const base = `${destination.platform}｜${destination.destinationId || "（未設定目的地）"}`;
  return destination.blockReason ? `${base}｜無法送出：${blockReasonLabel(destination.blockReason)}` : base;
}

function formatDate(value: string): string {
  return new Intl.DateTimeFormat("zh-TW", {
    year: "numeric", month: "2-digit", day: "2-digit",
    hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false
  }).format(new Date(value));
}

async function load() {
  const current = ++version;
  isLoading.value = true;
  loadError.value = "";
  actionError.value = "";
  statusMessage.value = "";
  previewed.value = null;
  isPreviewing.value = false;
  isSending.value = false;
  reconcilingId.value = null;
  try {
    const [destinationResponse, attemptResponse] = await Promise.all([
      apiRequest<ChatAnnouncementDestinationsResponse>("/api/chat-announcements/destinations"),
      apiRequest<{ items: ChatAnnouncementAttempt[] }>(announcementsPath(props.drawId))
    ]);
    if (current !== version) return;
    destinations.value = destinationResponse.data.destinations;
    variables.value = destinationResponse.data.variables;
    template.value = destinationResponse.data.defaultTemplate;
    const firstSendable = destinations.value.findIndex(destination => destination.blockReason === null);
    selectedIndex.value = firstSendable >= 0 ? firstSendable : destinations.value.length > 0 ? 0 : -1;
    attempts.value = attemptResponse.data.items;
  } catch (error) {
    if (current === version) loadError.value = accessMessage(error, "聊天室公告資料暫時無法載入，請重試。");
  } finally {
    if (current === version) isLoading.value = false;
  }
}

async function requestPreview() {
  if (!input.value || isPreviewing.value) return;
  const current = version;
  const isCurrent = previewRequests.begin();
  const requested = { ...input.value };
  isPreviewing.value = true;
  actionError.value = "";
  statusMessage.value = "";
  try {
    const response = await apiRequest<ChatAnnouncementPreview>(announcementsPath(props.drawId, "/preview"), {
      method: "POST", body: JSON.stringify(requested)
    });
    if (current === version && isCurrent()) previewed.value = { input: requested, result: response.data };
  } catch (error) {
    if (current === version && isCurrent()) actionError.value = accessMessage(error, "公告預覽暫時無法產生，請重試。");
  } finally {
    if (current === version && isCurrent()) isPreviewing.value = false;
  }
}

function cancelPreview() {
  previewRequests.invalidate();
  isPreviewing.value = false;
  previewed.value = null;
  actionError.value = "";
  statusMessage.value = "";
}

function patchPreview(changes: Partial<ChatAnnouncementPreview>) {
  if (previewed.value) previewed.value = { ...previewed.value, result: { ...previewed.value.result, ...changes } };
}

async function send() {
  if (!sendEnabled.value || !previewed.value) return;
  const current = version;
  const body = sendBody(previewed.value);
  isSending.value = true;
  actionError.value = "";
  statusMessage.value = "";
  try {
    const response = await apiRequest<ChatAnnouncementAttempt>(announcementsPath(props.drawId), {
      method: "POST", body
    });
    if (current !== version) return;
    attempts.value = upsertAttempt(attempts.value, response.data);
    patchPreview({ existingAttempt: response.data });
    statusMessage.value = `公告送出結果：${chatAnnouncementStatusLabels[response.data.status]}`;
  } catch (error) {
    if (current !== version) return;
    const details = errorDetails(error);
    if (error instanceof ApiError && error.status === 409 && typeof details.blockReason === "string") {
      patchPreview({ blockReason: details.blockReason as ChatAnnouncementPreview["blockReason"] });
      actionError.value = `無法送出：${blockReasonLabel(details.blockReason)}`;
    } else if (error instanceof ApiError && error.status === 409 && typeof details.conflictReason === "string") {
      if (previewed.value) previewed.value = withSendConflict(previewed.value, details.conflictReason);
      actionError.value = sendConflictLabel(details.conflictReason);
    } else if (error instanceof ApiError && error.status === 400 && Array.isArray(details.errors)) {
      patchPreview({ errors: details.errors as ChatAnnouncementTemplateError[] });
      actionError.value = "公告內容未通過檢查，請修改後重新預覽。";
    } else {
      actionError.value = accessMessage(error, "公告送出狀態未知，請重新整理送出紀錄或對帳後再決定是否重送。");
    }
  } finally {
    if (current === version) isSending.value = false;
  }
}

async function reconcile(attempt: ChatAnnouncementAttempt) {
  if (reconcilingId.value) return;
  const current = version;
  reconcilingId.value = attempt.attemptId;
  actionError.value = "";
  statusMessage.value = "";
  try {
    const response = await apiRequest<ChatAnnouncementAttempt>(announcementsPath(props.drawId, `/${encodeURIComponent(attempt.attemptId)}/reconcile`), { method: "POST" });
    if (current !== version) return;
    attempts.value = upsertAttempt(attempts.value, response.data);
    if (previewed.value?.result.existingAttempt?.attemptId === response.data.attemptId) patchPreview({ existingAttempt: response.data });
    statusMessage.value = `對帳結果：${chatAnnouncementStatusLabels[response.data.status]}`;
  } catch (error) {
    if (current !== version) return;
    if (error instanceof ApiError && error.status === 409) {
      const refreshed = await apiRequest<{ items: ChatAnnouncementAttempt[] }>(announcementsPath(props.drawId)).catch(() => null);
      if (current === version && refreshed) attempts.value = refreshed.data.items;
      // 409 means either the attempt already settled or no adapter can reconcile it; the server says which.
      actionError.value = error.message;
    } else {
      actionError.value = accessMessage(error, "對帳暫時無法完成，請稍後重試。");
    }
  } finally {
    if (current === version) reconcilingId.value = null;
  }
}

watch(() => props.drawId, () => { void load(); }, { immediate: true });
</script>

<template>
  <section class="chat-announcement" aria-label="聊天室公告">
    <h3>聊天室公告</h3>
    <p class="chat-announcement-note">公告只會在按下「送出公告」後送出；預覽與取消都不會送出任何訊息。</p>

    <div v-if="isLoading" class="chat-announcement-state" role="status">正在載入聊天室公告設定…</div>
    <div v-else-if="loadError" class="chat-announcement-state chat-announcement-error" role="alert">
      <span>{{ loadError }}</span>
      <v-btn color="primary" @click="load">重新載入</v-btn>
    </div>
    <template v-else>
      <div class="chat-announcement-form">
        <div class="chat-announcement-field">
          <label for="chat-announcement-destination">公告目的地</label>
          <select id="chat-announcement-destination" v-model.number="selectedIndex" :disabled="destinations.length === 0 || isSending">
            <option v-if="destinations.length === 0" :value="-1">尚無可用的聊天室目的地</option>
            <option v-for="(destination, index) in destinations" :key="`${destination.platform}:${destination.destinationId}`" :value="index">{{ destinationLabel(destination) }}</option>
          </select>
          <p v-if="selectedDestination?.blockReason" class="chat-announcement-block" data-testid="chat-announcement-destination-block">
            無法送出：{{ blockReasonLabel(selectedDestination.blockReason) }}
          </p>
          <p v-else-if="selectedDestination" class="chat-announcement-hint">
            上限 {{ selectedDestination.maxLength }} 字，{{ selectedDestination.allowsLineBreaks ? "可換行" : "不可換行" }}
          </p>
        </div>
        <div class="chat-announcement-field">
          <label for="chat-announcement-template">公告模板</label>
          <textarea id="chat-announcement-template" v-model="template" rows="3" :disabled="isSending" />
          <p class="chat-announcement-hint">
            可用變數：<template v-for="(variable, index) in variables" :key="variable"><code v-text="`{{${variable}}}`" />{{ chatAnnouncementVariableHints[variable] ? `（${chatAnnouncementVariableHints[variable]}）` : "" }}{{ index < variables.length - 1 ? "、" : "" }}</template>
          </p>
        </div>
      </div>
      <div class="chat-announcement-actions">
        <v-btn color="secondary" variant="outlined" :loading="isPreviewing" :disabled="!input || isPreviewing || isSending" @click="requestPreview">預覽</v-btn>
        <v-btn v-if="previewed" variant="text" :disabled="isSending" @click="cancelPreview">取消</v-btn>
        <v-btn color="primary" :loading="isSending" :disabled="!sendEnabled" @click="send">送出公告</v-btn>
      </div>

      <div v-if="actionError" class="chat-announcement-state chat-announcement-error" role="alert">{{ actionError }}</div>
      <div v-if="statusMessage" class="chat-announcement-status" role="status">{{ statusMessage }}</div>

      <section v-if="previewed" class="chat-announcement-preview" aria-label="公告預覽">
        <p v-if="isPreviewStale" class="chat-announcement-block">目的地或模板已變更，請重新預覽後再送出。</p>
        <dl>
          <div><dt>目的地</dt><dd>{{ previewed.result.platform }}｜{{ previewed.result.destinationId || "（未設定目的地）" }}</dd></div>
          <div><dt>得獎者</dt><dd>{{ previewed.result.winnerDisplayName }}</dd></div>
          <div><dt>獎項</dt><dd>{{ previewed.result.prizeName }}</dd></div>
          <div><dt>字數</dt><dd data-testid="chat-announcement-length">{{ previewed.result.length }} / {{ previewed.result.maxLength }}</dd></div>
        </dl>
        <pre class="chat-announcement-text" data-testid="chat-announcement-preview-text">{{ previewed.result.text ?? "（公告內容含有私人識別資料或憑證，不顯示）" }}</pre>
        <p v-if="previewed.result.blockReason" class="chat-announcement-block" data-testid="chat-announcement-preview-block">無法送出：{{ blockReasonLabel(previewed.result.blockReason) }}</p>
        <ul v-if="previewed.result.errors.length > 0" class="chat-announcement-errors" aria-label="模板錯誤">
          <li v-for="(error, index) in previewed.result.errors" :key="`${error.code}:${index}`">{{ templateErrorLabel(error) }}</li>
        </ul>
        <p v-if="previewed.result.existingAttempt?.status === 'pending' && previewed.result.existingAttempt.text !== previewed.result.text" class="chat-announcement-block" data-testid="chat-announcement-pending-conflict">
          {{ sendConflictLabel("pending_text_mismatch") }}
        </p>
        <p v-if="previewed.result.existingAttempt && previewed.result.existingAttempt.status !== 'pending'" class="chat-announcement-existing" data-testid="chat-announcement-existing">
          這則公告已於 {{ formatDate(previewed.result.existingAttempt.createdAtUtc) }} 建立送出紀錄（{{ chatAnnouncementStatusLabels[previewed.result.existingAttempt.status] }}），不會重複送出。
        </p>
      </section>

      <section class="chat-announcement-attempts" aria-label="公告送出紀錄">
        <h4>送出紀錄</h4>
        <p v-if="attempts.length === 0" class="chat-announcement-hint">這筆抽獎尚未送出任何公告。</p>
        <ul v-else>
          <li v-for="attempt in attempts" :key="attempt.attemptId" :data-status="attempt.status" data-testid="chat-announcement-attempt">
            <div class="chat-announcement-attempt-head">
              <strong :class="`chat-announcement-status--${attempt.status}`">{{ chatAnnouncementStatusLabels[attempt.status] }}</strong>
              <span>{{ attempt.platform }}｜{{ attempt.destinationId || "（未設定目的地）" }}</span>
              <time :datetime="attempt.updatedAtUtc">{{ formatDate(attempt.updatedAtUtc) }}</time>
              <v-btn v-if="canReconcile(attempt)" size="small" variant="outlined" :loading="reconcilingId === attempt.attemptId" :disabled="reconcilingId !== null" @click="reconcile(attempt)">對帳</v-btn>
            </div>
            <div v-if="attempt.reasonCode" class="chat-announcement-hint">原因：{{ attemptReasonLabel(attempt.reasonCode) }}</div>
            <div v-if="attempt.reconcileReasonCode" class="chat-announcement-hint">對帳：{{ attemptReasonLabel(attempt.reconcileReasonCode) }}</div>
            <div class="chat-announcement-attempt-text">{{ attempt.text }}</div>
          </li>
        </ul>
      </section>
    </template>
  </section>
</template>

<style scoped>
.chat-announcement { margin-top: 20px; padding: 16px; border: 1px solid #dce3ec; border-radius: 12px; background: #fffdf8; }
.chat-announcement h3 { margin: 0 0 6px; font-size: 1rem; }
.chat-announcement h4 { margin: 0 0 8px; font-size: .92rem; }
.chat-announcement-note, .chat-announcement-hint { margin: 4px 0 0; color: #607089; font-size: .86rem; line-height: 1.5; }
.chat-announcement-form { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1.4fr); gap: 12px; margin-top: 12px; }
.chat-announcement-field { display: grid; gap: 6px; align-content: start; }
.chat-announcement-field label { color: #607089; font-size: .88rem; font-weight: 700; }
.chat-announcement-field select, .chat-announcement-field textarea { width: 100%; min-width: 0; padding: 8px 10px; border: 1px solid #cbd5e1; border-radius: 8px; background: white; color: #10233f; font: inherit; }
.chat-announcement-field select:focus-visible, .chat-announcement-field textarea:focus-visible { outline: 3px solid #2563eb55; outline-offset: 2px; }
.chat-announcement-actions { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 12px; }
.chat-announcement-state { margin-top: 12px; padding: 12px; border-radius: 8px; background: #f8fafc; }
.chat-announcement-error { display: flex; justify-content: space-between; align-items: center; gap: 12px; border: 1px solid #fecaca; background: #fffafa; color: #991b1b; }
.chat-announcement-status { margin-top: 12px; color: #166534; font-weight: 700; }
.chat-announcement-block { margin: 6px 0 0; color: #9a3412; font-weight: 700; }
.chat-announcement-preview { margin-top: 12px; padding: 12px; border-radius: 10px; background: #f8fafc; }
.chat-announcement-preview dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(10rem, 1fr)); gap: 8px; margin: 0; }
.chat-announcement-preview dt { color: #607089; font-size: .78rem; font-weight: 700; }
.chat-announcement-preview dd { margin: 0; overflow-wrap: anywhere; }
.chat-announcement-text { margin: 10px 0 0; padding: 10px; border: 1px dashed #cbd5e1; border-radius: 8px; background: white; white-space: pre-wrap; overflow-wrap: anywhere; font: inherit; }
.chat-announcement-errors { margin: 8px 0 0; padding-left: 1.2rem; color: #991b1b; }
.chat-announcement-existing { margin: 8px 0 0; color: #1e3a8a; font-weight: 700; }
.chat-announcement-attempts { margin-top: 16px; }
.chat-announcement-attempts ul { display: grid; gap: 8px; margin: 0; padding: 0; list-style: none; }
.chat-announcement-attempts li { padding: 10px; border: 1px solid #e2e8f0; border-radius: 8px; background: white; }
.chat-announcement-attempt-head { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
.chat-announcement-attempt-head time { color: #607089; font-size: .84rem; }
.chat-announcement-attempt-text { margin-top: 4px; overflow-wrap: anywhere; }
.chat-announcement-status--succeeded { color: #166534; }
.chat-announcement-status--failed { color: #991b1b; }
.chat-announcement-status--unknown, .chat-announcement-status--sending, .chat-announcement-status--pending { color: #9a3412; }
@media (max-width: 700px) { .chat-announcement-form { grid-template-columns: 1fr; } .chat-announcement-error { flex-direction: column; align-items: flex-start; } }
</style>
