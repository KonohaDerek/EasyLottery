import { randomUUID } from "node:crypto";
import { expect, test } from "./fixtures.mjs";

async function adminHeaders(request) {
  const response = await request.get("/api/test/session-token");
  expect(response.ok()).toBeTruthy();
  return { "X-EasyLottery-Session-Token": (await response.json()).token };
}

function drawPayload(drawId, winner, prize) {
  return {
    drawId,
    winnerParticipantId: "e2e-ticket-winner",
    ruleSnapshot: {
      algorithmVersion: "secure-random-index-v1",
      eligibilityPolicyVersion: "not-previously-won-v1",
      groupWinnerPolicyVersion: "exclude-lottery-group-after-win-v1",
      eligibleEntryCount: 2,
      prizeSelectionPolicyVersion: "first-remaining-prize-v1",
      prizeQueue: [prize, "E2E 次獎"]
    },
    participants: [
      { participantId: "e2e-ticket-winner", lotteryGroupId: "e2e-group-winner", displayName: winner, externalIdentity: { platform: "youtube", accountId: "UC-e2e-private" }, level: "", group: "", tags: [], eligibilityStatus: "eligible" },
      { participantId: "e2e-ticket-other", lotteryGroupId: "e2e-group-other", displayName: "E2E 未得獎觀眾", level: "", group: "", tags: [], eligibilityStatus: "eligible" }
    ]
  };
}

test("核心抽獎 OBS 舞台：唯讀 token 只能讀取，揭曉來自已保存紀錄且不重複", async ({ request }) => {
  const headers = await adminHeaders(request);
  const round = await request.post("/api/core-lottery/stage/new-round", { headers });
  expect(round.ok()).toBeTruthy();
  const stageId = (await round.json()).stageId;

  expect((await request.post("/api/obs-sessions", { headers, data: { resourceKind: "core-lottery", resourceId: stageId, scopes: ["control"] } })).status()).toBe(400);
  const issued = await request.post("/api/obs-sessions", { headers, data: { resourceKind: "core-lottery", resourceId: stageId, scopes: ["read"] } });
  expect(issued.ok()).toBeTruthy();
  const obsHeaders = { "X-EasyLottery-Session-Token": (await issued.json()).token };

  expect((await request.put("/api/core-lottery/stage/display", { headers, data: { participantCount: 2, entryCount: 2, currentPrize: "E2E 頭獎" } })).ok()).toBeTruthy();
  expect((await request.post("/api/core-lottery/stage/countdown", { headers, data: { seconds: 5 } })).ok()).toBeTruthy();

  const counting = await (await request.get(`/api/core-lottery/stage/${stageId}`, { headers: obsHeaders })).json();
  expect(counting).toMatchObject({ stageId, participantCount: 2, entryCount: 2, currentPrize: "E2E 頭獎", reveals: [] });
  expect(counting.countdownEndsAtUtc).toBeTruthy();

  for (const [method, path, data] of [
    ["put", "/api/core-lottery/stage/display", { participantCount: 9, entryCount: 9, currentPrize: "竄改" }],
    ["post", "/api/core-lottery/stage/countdown", { seconds: 3 }],
    ["delete", "/api/core-lottery/stage/countdown"],
    ["post", "/api/core-lottery/stage/new-round"],
    ["post", "/api/core-lottery/stage/rotate"],
    ["post", "/api/lottery-draw-records", drawPayload(randomUUID(), "竄改者", "竄改獎")]
  ]) {
    const response = await request[method](path, { headers: obsHeaders, ...(data ? { data } : {}) });
    expect(response.status(), `${method} ${path}`).toBe(403);
  }

  const drawId = randomUUID();
  expect((await request.post("/api/lottery-draw-records", { headers, data: drawPayload(drawId, "E2E 得獎者", "E2E 頭獎") })).status()).toBe(201);
  expect((await request.post("/api/lottery-draw-records", { headers, data: drawPayload(drawId, "E2E 得獎者", "E2E 頭獎") })).status()).toBe(200);

  const revealed = await (await request.get(`/api/core-lottery/stage/${stageId}`, { headers: obsHeaders })).json();
  expect(revealed.revision).toBeGreaterThan(counting.revision);
  expect(revealed.countdownEndsAtUtc).toBeNull();
  expect(revealed.reveals).toEqual([{ drawId, winnerDisplayName: "E2E 得獎者", prizeName: "E2E 頭獎", revealedAtUtc: expect.any(String) }]);
  expect(JSON.stringify(revealed)).not.toMatch(/e2e-ticket|e2e-group|UC-e2e-private|未得獎/);

  const rotated = await (await request.post("/api/core-lottery/stage/rotate", { headers })).json();
  expect(rotated.stageId).not.toBe(stageId);
  expect((await request.get(`/api/core-lottery/stage/${stageId}`, { headers: obsHeaders })).status()).toBe(404);
});
