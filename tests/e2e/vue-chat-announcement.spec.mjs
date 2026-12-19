import { expect, test } from "./fixtures.mjs";

const drawId = "fd366ac8-0dae-4677-a3c6-515b5baf137b";
const defaultTemplate = "🎉 恭喜 {{winner}} 抽中「{{prize}}」！";
const record = {
  drawId, drawnAtUtc: "2026-12-19T12:00:00Z", winnerParticipantId: "ticket-winner-1", winnerDisplayName: "合成觀眾 1",
  prizeName: "合成特獎", participantCount: 2, eligibleEntryCount: 2
};
const destinations = [
  { platform: "YouTube", destinationId: "synthetic-live-chat", maxLength: 200, allowsLineBreaks: false, blockReason: "adapter_not_implemented" },
  { platform: "Mock", destinationId: "mock-room", maxLength: 200, allowsLineBreaks: false, blockReason: null }
];

async function installAdminToken(page) {
  const payload = Buffer.from(JSON.stringify({ token_use: "admin", exp: 2_000_000_000 })).toString("base64url");
  await page.addInitScript(token => sessionStorage.setItem("easy-lottery.session-token", token), `synthetic.${payload}.signature`);
}

function json(route, status, body) {
  return route.fulfill({ status, contentType: "application/json", body: JSON.stringify(body) });
}

async function installApi(page, { sendStatus = "succeeded", reconcileStatus = "succeeded", sendGate = null } = {}) {
  const api = { attempts: [], previewPosts: 0, sendPosts: 0, reconcilePosts: 0, prizeName: record.prizeName };
  const keyFor = body => `${drawId}:${body.platform}:${body.destinationId}:${Buffer.from(body.template).toString("hex").slice(0, 16)}`;
  const render = body => body.template.replaceAll("{{winner}}", record.winnerDisplayName).replaceAll("{{prize}}", api.prizeName);
  const digestFor = body => `${keyFor(body)}:${render(body)}`;
  await page.route("**/api/chat-announcements/destinations", route => json(route, 200, {
    destinations, variables: ["winner", "prize", "entryCount"], defaultTemplate
  }));
  await page.route("**/api/lottery-draw-records**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const announcements = `/api/lottery-draw-records/${drawId}/announcements`;
    if (path === `${announcements}/preview`) {
      api.previewPosts++;
      const body = request.postDataJSON();
      const destination = destinations.find(item => item.platform === body.platform && item.destinationId === body.destinationId);
      const text = render(body);
      return json(route, 200, {
        drawId, platform: body.platform, destinationId: body.destinationId, winnerDisplayName: record.winnerDisplayName,
        prizeName: api.prizeName, text, length: [...text].length, maxLength: destination.maxLength, templateVersion: "0123456789abcdef",
        idempotencyKey: keyFor(body), previewDigest: digestFor(body), errors: [], blockReason: destination.blockReason,
        existingAttempt: api.attempts.find(item => item.idempotencyKey === keyFor(body)) ?? null
      });
    }
    if (path === announcements && request.method() === "POST") {
      api.sendPosts++;
      if (sendGate) await sendGate;
      const body = request.postDataJSON();
      const existing = api.attempts.find(item => item.idempotencyKey === keyFor(body));
      if (existing) return json(route, 200, existing);
      if (body.previewDigest !== digestFor(body)) return json(route, 409, { error: "公告內容和預覽不同。", conflictReason: "preview_stale" });
      const now = new Date().toISOString();
      const attempt = {
        attemptId: `00000000-0000-4000-8000-00000000000${api.attempts.length + 1}`, drawId, idempotencyKey: keyFor(body),
        platform: body.platform, destinationId: body.destinationId, templateVersion: "0123456789abcdef",
        text: render(body),
        status: sendStatus, reasonCode: sendStatus === "unknown" ? "timeout" : null,
        providerMessageId: sendStatus === "succeeded" ? "mock-message-1" : null, createdAtUtc: now, updatedAtUtc: now
      };
      api.attempts.unshift(attempt);
      return json(route, 201, attempt);
    }
    if (path === announcements) return json(route, 200, { items: api.attempts });
    const reconcile = path.match(/\/announcements\/([^/]+)\/reconcile$/);
    if (reconcile) {
      api.reconcilePosts++;
      const attempt = api.attempts.find(item => item.attemptId === reconcile[1]);
      Object.assign(attempt, { status: reconcileStatus, reasonCode: null, updatedAtUtc: new Date().toISOString() });
      return json(route, 200, attempt);
    }
    if (path.endsWith("/summary")) return json(route, 200, record);
    if (path.endsWith("/participants")) return json(route, 200, { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 1 });
    return json(route, 200, { items: [record], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 });
  });
  return api;
}

async function openPanel(page, baseURL) {
  if (!page.url().includes("/lottery-draw-records")) await page.goto(`${baseURL}/lottery-draw-records`, { waitUntil: "networkidle" });
  await page.getByRole("button", { name: `檢視紀錄 ${drawId}` }).click();
  const panel = page.getByLabel("聊天室公告", { exact: true });
  await expect(panel.getByLabel("公告模板")).toHaveValue(defaultTemplate);
  return panel;
}

test("preview and cancel never send an announcement", async ({ page, baseURL }) => {
  await installAdminToken(page);
  const api = await installApi(page);
  const panel = await openPanel(page, baseURL);
  await expect(panel.getByLabel("公告目的地")).toHaveValue("1");
  await expect(panel.getByRole("button", { name: "送出公告" })).toBeDisabled();
  await panel.getByRole("button", { name: "預覽" }).click();
  const preview = panel.getByLabel("公告預覽");
  await expect(preview.getByTestId("chat-announcement-preview-text")).toHaveText("🎉 恭喜 合成觀眾 1 抽中「合成特獎」！");
  await expect(preview).toContainText("合成觀眾 1");
  await expect(preview).toContainText("合成特獎");
  await expect(preview).toContainText("Mock｜mock-room");
  await expect(preview.getByTestId("chat-announcement-length")).toHaveText("21 / 200");
  await expect(panel.getByRole("button", { name: "送出公告" })).toBeEnabled();
  await panel.getByLabel("公告模板").fill("恭喜 {{winner}}");
  await expect(panel.getByRole("button", { name: "送出公告" })).toBeDisabled();
  await expect(preview).toContainText("請重新預覽");
  await panel.getByRole("button", { name: "取消" }).click();
  await expect(panel.getByLabel("公告預覽")).toHaveCount(0);
  await expect(panel.getByRole("button", { name: "送出公告" })).toBeDisabled();
  expect(api.previewPosts).toBe(1);
  expect(api.sendPosts).toBe(0);
});

test("a real platform without an adapter is blocked and cannot be sent", async ({ page, baseURL }) => {
  await installAdminToken(page);
  const api = await installApi(page);
  const panel = await openPanel(page, baseURL);
  await panel.getByLabel("公告目的地").selectOption({ index: 0 });
  await expect(panel.getByTestId("chat-announcement-destination-block")).toContainText("adapter 尚未實作");
  await panel.getByRole("button", { name: "預覽" }).click();
  await expect(panel.getByTestId("chat-announcement-preview-block")).toContainText("adapter 尚未實作");
  await expect(panel.getByRole("button", { name: "送出公告" })).toBeDisabled();
  expect(api.sendPosts).toBe(0);
});

test("double-clicking send issues one request and the attempt survives a reload", async ({ page, baseURL }) => {
  await installAdminToken(page);
  let releaseSend;
  const api = await installApi(page, { sendGate: new Promise(resolve => { releaseSend = resolve; }) });
  const panel = await openPanel(page, baseURL);
  await panel.getByRole("button", { name: "預覽" }).click();
  const send = panel.getByRole("button", { name: "送出公告" });
  await expect(send).toBeEnabled();
  await send.dblclick();
  await expect(send).toBeDisabled();
  await expect.poll(() => api.sendPosts).toBe(1);
  releaseSend();
  const attempt = panel.getByTestId("chat-announcement-attempt");
  await expect(attempt).toHaveCount(1);
  await expect(attempt).toContainText("已送出");
  await expect(panel.getByRole("status")).toContainText("已送出");
  await expect(panel.getByTestId("chat-announcement-existing")).toContainText("不會重複送出");
  await expect(send).toBeDisabled();
  expect(api.sendPosts).toBe(1);

  await page.reload({ waitUntil: "networkidle" });
  const reloaded = await openPanel(page, baseURL);
  await expect(reloaded.getByTestId("chat-announcement-attempt")).toContainText("已送出");
  await expect(reloaded.getByTestId("chat-announcement-attempt")).toContainText("Mock｜mock-room");
  await reloaded.getByRole("button", { name: "預覽" }).click();
  await expect(reloaded.getByTestId("chat-announcement-existing")).toContainText("不會重複送出");
  await expect(reloaded.getByRole("button", { name: "送出公告" })).toBeDisabled();
  expect(api.sendPosts).toBe(1);
});

test("an unknown attempt offers reconcile and shows the reconciled status", async ({ page, baseURL }) => {
  await installAdminToken(page);
  const api = await installApi(page, { sendStatus: "unknown" });
  const panel = await openPanel(page, baseURL);
  await panel.getByRole("button", { name: "預覽" }).click();
  await panel.getByRole("button", { name: "送出公告" }).click();
  const attempt = panel.getByTestId("chat-announcement-attempt");
  await expect(attempt).toContainText("結果不明");
  await expect(attempt).toContainText("送出逾時");
  await attempt.getByRole("button", { name: "對帳" }).click();
  await expect(attempt).toContainText("已送出");
  await expect(attempt.getByRole("button", { name: "對帳" })).toHaveCount(0);
  expect(api.reconcilePosts).toBe(1);
  expect(api.sendPosts).toBe(1);
});

test("a send whose draw changed after the preview is refused until a fresh preview", async ({ page, baseURL }) => {
  await installAdminToken(page);
  const api = await installApi(page);
  const panel = await openPanel(page, baseURL);
  await panel.getByRole("button", { name: "預覽" }).click();
  const send = panel.getByRole("button", { name: "送出公告" });
  await expect(send).toBeEnabled();
  api.prizeName = "更正特獎";
  await send.click();
  await expect(panel.getByRole("alert")).toContainText("請重新預覽");
  await expect(send).toBeDisabled();
  await expect(panel.getByTestId("chat-announcement-attempt")).toHaveCount(0);

  await panel.getByRole("button", { name: "預覽" }).click();
  await expect(panel.getByTestId("chat-announcement-preview-text")).toHaveText("🎉 恭喜 合成觀眾 1 抽中「更正特獎」！");
  await send.click();
  await expect(panel.getByTestId("chat-announcement-attempt")).toContainText("更正特獎");
  expect(api.sendPosts).toBe(2);
});
