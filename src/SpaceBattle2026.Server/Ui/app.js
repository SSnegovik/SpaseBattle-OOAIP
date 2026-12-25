"use strict";

const SAMPLE_PROGRAM = [
  "using System;",
  "using System.Collections.Generic;",
  "using System.Linq;",
  "using SpaceBattle2026.Core;",
  "",
  "public sealed class HunterProgram : IPlayerProgram",
  "{",
  "    public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)",
  "    {",
  "        var ship = snapshot.Vessels",
  "            .Where(v => v.PlayerId == playerId && v.IsActive)",
  "            .OrderBy(v => v.VesselId)",
  "            .First();",
  "        var target = snapshot.Vessels",
  "            .Where(v => v.PlayerId != playerId && v.IsActive)",
  "            .OrderBy(v => Math.Abs(v.Position.X - ship.Position.X) + Math.Abs(v.Position.Y - ship.Position.Y))",
  "            .FirstOrDefault();",
  "        if (target is null)",
  "            return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];",
  "",
  "        var dx = target.Position.X - ship.Position.X;",
  "        var dy = target.Position.Y - ship.Position.Y;",
  "        var horizontal = ship.Velocity.X != 0;",
  "        var along = horizontal ? dx : dy;",
  "        var across = horizontal ? dy : dx;",
  "        var speed = horizontal ? ship.Velocity.X : ship.Velocity.Y;",
  "        var toward = along != 0 && Math.Sign(along) == Math.Sign(speed);",
  "        if (!toward)",
  "            return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];",
  "        if (across == 0 && ship.Missiles > 0)",
  "            return [CombatOrder.Fire(playerId, ship.VesselId)];",
  "        return [CombatOrder.Move(playerId, ship.VesselId)];",
  "    }",
  "}",
].join("\n");

const statusNames = { InProgress: "Идёт бой", Won: "Победа", Draw: "Ничья" };
const outcomeNames = { Won: "Победа", Draw: "Ничья", InProgress: "Бой не завершён" };

const state = {
  token: localStorage.getItem("sb_token"),
  player: null,
  scenarios: [],
  programs: [],
  selectedScenario: null,
  selectedVersion: null,
  authMode: "login",
  replay: null,
  replayTimer: null,
  battleWatchSocket: null,
  battleWatchTimer: null,
  battleAbort: null,
  streamSocket: null,
  streamId: null,
  streamTimer: null
};

function el(id) { return document.getElementById(id); }

function showAuthError(message) {
  const node = el("auth-error");
  node.textContent = message;
  node.classList.toggle("hidden", !message);
}

function showBattleError(message) {
  const node = el("battle-error");
  node.textContent = message;
  node.classList.toggle("hidden", !message);
}

async function api(path, options) {
  const response = await fetch(path, options);
  const text = await response.text();
  const body = text ? JSON.parse(text) : null;
  if (!response.ok) {
    const message = body && body.message ? body.message : "Ошибка запроса (" + response.status + ")";
    throw new Error(message);
  }
  return body;
}

function postJson(path, payload, signal) {
  return api(path, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload),
    signal: signal
  });
}

function tokenQuery() {
  return "?token=" + encodeURIComponent(state.token);
}

function setAuthMode(mode) {
  state.authMode = mode;
  el("tab-login").classList.toggle("active", mode === "login");
  el("tab-register").classList.toggle("active", mode === "register");
  el("auth-submit").textContent = mode === "login" ? "Войти" : "Зарегистрироваться";
  showAuthError("");
}

function logout() {
  localStorage.removeItem("sb_token");
  state.token = null;
  state.player = null;
  state.replay = null;
  el("app-view").classList.add("hidden");
  el("auth-view").classList.remove("hidden");
  el("user-bar").classList.add("hidden");
}

async function submitAuth(event) {
  event.preventDefault();
  showAuthError("");
  const login = el("auth-login").value.trim();
  const password = el("auth-password").value;
  const path = state.authMode === "login" ? "/api/login" : "/api/register";
  try {
    const session = await postJson(path, { login: login, password: password });
    state.token = session.token;
    localStorage.setItem("sb_token", state.token);
    state.player = session.player;
    await enterApp();
  } catch (error) {
    showAuthError(error.message);
  }
}

async function enterApp() {
  el("auth-view").classList.add("hidden");
  el("app-view").classList.remove("hidden");
  el("user-bar").classList.remove("hidden");
  if (!el("program-source").value) {
    el("program-source").value = SAMPLE_PROGRAM;
  }
  await refreshProfile();
  await Promise.all([loadScenarios(), loadPrograms(), loadRating()]);
}

async function refreshProfile() {
  const profile = await api("/api/profile" + tokenQuery());
  state.player = profile.player;
  const stats = profile.stats;
  el("user-name").textContent = profile.player.login;
  el("user-rating").textContent = "рейтинг " + profile.player.rating + " · побед " + stats.wins + " · поражений " + stats.losses + " · ничьих " + stats.draws;
}

async function loadScenarios() {
  state.scenarios = await api("/api/scenarios");
  const container = el("scenarios");
  container.textContent = "";
  if (state.selectedScenario === null && state.scenarios.length > 0) {
    state.selectedScenario = state.scenarios[0].id;
  }
  for (const scenario of state.scenarios) {
    const card = document.createElement("button");
    card.type = "button";
    card.className = "scenario-card" + (scenario.id === state.selectedScenario ? " active" : "");
    card.dataset.id = scenario.id;
    const title = document.createElement("strong");
    title.textContent = scenario.name;
    const text = document.createElement("span");
    text.textContent = scenario.description;
    card.appendChild(title);
    card.appendChild(text);
    card.addEventListener("click", function () {
      state.selectedScenario = scenario.id;
      loadScenarios();
    });
    container.appendChild(card);
  }
}

async function loadPrograms() {
  state.programs = await api("/api/programs" + tokenQuery());
  const list = el("program-list");
  list.textContent = "";
  const select = el("program-select");
  select.textContent = "";
  const admitted = state.programs.filter(function (item) { return item.status === "Admitted"; });
  for (const item of state.programs.slice().reverse()) {
    const row = document.createElement("div");
    row.className = "program-row";
    const head = document.createElement("div");
    head.innerHTML = "<strong>версия #" + item.versionId + "</strong> <span class=\"badge " + item.status + "\">" + item.status + "</span>";
    row.appendChild(head);
    if (item.rejectionReasons.length > 0) {
      const reasons = document.createElement("div");
      reasons.className = "reasons";
      reasons.textContent = item.rejectionReasons.join("; ");
      row.appendChild(reasons);
    }
    list.appendChild(row);
  }
  if (state.programs.length === 0) {
    const empty = document.createElement("p");
    empty.className = "hint";
    empty.textContent = "Версий пока нет — загрузите программу.";
    list.appendChild(empty);
  }
  for (const item of admitted) {
    const option = document.createElement("option");
    option.value = String(item.versionId);
    option.textContent = "версия #" + item.versionId;
    select.appendChild(option);
  }
  if (admitted.length === 0) {
    const option = document.createElement("option");
    option.value = "";
    option.textContent = "нет допущенных версий";
    select.appendChild(option);
  }
  const stillExists = admitted.some(function (item) { return item.versionId === state.selectedVersion; });
  if (!stillExists) {
    state.selectedVersion = admitted.length > 0 ? admitted[admitted.length - 1].versionId : null;
  }
  select.value = state.selectedVersion === null ? "" : String(state.selectedVersion);
}

async function uploadProgram() {
  const message = el("upload-message");
  message.textContent = "Проверяем программу…";
  try {
    const revision = await postJson("/api/programs", {
      token: state.token,
      source: el("program-source").value
    });
    message.textContent = revision.status === "Admitted"
      ? "Версия #" + revision.versionId + " допущена к бою."
      : "Версия #" + revision.versionId + " отклонена: " + revision.rejectionReasons.join("; ");
    await loadPrograms();
  } catch (error) {
    message.textContent = error.message;
  }
}

async function loadRating() {
  const [leaderboard, history] = await Promise.all([
    api("/api/leaderboard"),
    api("/api/history")
  ]);
  const table = el("leaderboard");
  table.textContent = "";
  const header = document.createElement("div");
  header.className = "table-row head";
  header.innerHTML = "<span>Место</span><span>Игрок</span><span>Рейтинг</span><span>В / Н / П</span>";
  table.appendChild(header);
  leaderboard.forEach(function (row, index) {
    const line = document.createElement("div");
    line.className = "table-row";
    line.innerHTML = "<span>" + (index + 1) + "</span><span>" + escapeHtml(row.login) + "</span><span>" + row.rating + "</span><span>" + row.wins + " / " + row.draws + " / " + row.losses + "</span>";
    table.appendChild(line);
  });

  const logins = {};
  for (const row of leaderboard) logins[row.playerId] = row.login;
  const list = el("history");
  list.textContent = "";
  if (history.length === 0) {
    const empty = document.createElement("p");
    empty.className = "hint";
    empty.textContent = "Боёв ещё не было.";
    list.appendChild(empty);
  }
  for (const match of history.slice().reverse()) {
    const item = document.createElement("div");
    item.className = "history-row";
    const winner = match.winnerPlayerId === null ? "ничья" : "победитель " + (logins[match.winnerPlayerId] || ("#" + match.winnerPlayerId));
    item.textContent = "Бой #" + match.matchId + " · " + match.ruleSetId + " · " + (logins[match.player1Id] || match.player1Id) + " vs " + (logins[match.player2Id] || match.player2Id) + " · " + outcomeNames[match.outcome] + " · " + winner + " · рейтинг " + match.player1RatingBefore + "→" + match.player1RatingAfter + " / " + match.player2RatingBefore + "→" + match.player2RatingAfter;
    list.appendChild(item);
  }
}

function escapeHtml(text) {
  return String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
}

async function startBattle() {
  showBattleError("");
  if (!state.selectedScenario) {
    showBattleError("Выберите сценарий боя.");
    return;
  }
  if (!state.selectedVersion) {
    showBattleError("Нужна допущенная программа — загрузите её на вкладке «Мой код».");
    return;
  }
  el("start-battle").disabled = true;
  el("cancel-search").classList.remove("hidden");
  el("replay-state").textContent = "Поиск соперника…";
  el("result-panel").classList.add("hidden");
  el("battle-id").textContent = "—";
  el("step").textContent = "—";
  el("status").textContent = "—";
  el("winner").textContent = "—";
  startBattleWatch();
  const controller = new AbortController();
  state.battleAbort = controller;
  try {
    const battle = await postJson("/api/battle", {
      token: state.token,
      scenarioId: state.selectedScenario,
      versionId: state.selectedVersion
    }, controller.signal);
    stopBattleWatch();
    showResult(battle);
    startReplay(battle);
    await refreshProfile();
    await loadRating();
  } catch (error) {
    stopBattleWatch();
    if (error.name === "AbortError") {
      el("replay-state").textContent = "Поиск отменён.";
    } else {
      showBattleError(error.message);
      el("replay-state").textContent = "Бой не запущен.";
    }
  } finally {
    if (state.battleAbort === controller) state.battleAbort = null;
    el("cancel-search").classList.add("hidden");
    el("start-battle").disabled = false;
  }
}

async function cancelSearch() {
  const controller = state.battleAbort;
  if (!controller) return;
  state.battleAbort = null;
  controller.abort();
  stopBattleWatch();
  try {
    await postJson("/api/battle/cancel", { token: state.token });
  } catch (error) {
  }
  el("replay-state").textContent = "Поиск отменён.";
  el("cancel-search").classList.add("hidden");
  el("start-battle").disabled = false;
}

function startBattleWatch() {
  stopBattleWatch();
  state.battleWatchTimer = setInterval(function () {
    if (state.battleWatchSocket) return;
    api("/streams").then(function (items) {
      const active = items.filter(function (item) { return item.gameId >= 1000; });
      if (active.length === 0 || state.battleWatchSocket) return;
      connectBattleWatch(active[0].gameId);
    }).catch(function () {
    });
  }, 150);
}

function stopBattleWatch() {
  if (state.battleWatchTimer) {
    clearInterval(state.battleWatchTimer);
    state.battleWatchTimer = null;
  }
  if (state.battleWatchSocket) {
    state.battleWatchSocket.onclose = null;
    state.battleWatchSocket.close();
    state.battleWatchSocket = null;
  }
}

function connectBattleWatch(gameId) {
  const protocol = location.protocol === "https:" ? "wss://" : "ws://";
  const socket = new WebSocket(protocol + location.host + "/stream?gameId=" + gameId);
  state.battleWatchSocket = socket;
  socket.onopen = function () { el("replay-state").textContent = "Бой идёт…"; };
  socket.onmessage = function (event) {
    const message = JSON.parse(event.data);
    if (message.type !== "battleSnapshot" || state.battleWatchSocket !== socket) return;
    paintBattleSnapshot(message.snapshot);
  };
  socket.onclose = function () {
    if (state.battleWatchSocket === socket) state.battleWatchSocket = null;
  };
}

function paintBattleSnapshot(battleSnapshot) {
  el("step").textContent = String(battleSnapshot.step);
  el("status").textContent = statusNames[battleSnapshot.status] || battleSnapshot.status;
  el("winner").textContent = battleSnapshot.winnerPlayerId === null ? "—" : "Игрок " + battleSnapshot.winnerPlayerId;
  const first = battleSnapshot.vessels.length > 0 ? battleSnapshot.vessels[0].playerId : 0;
  paint(el("field"), battleSnapshot, first);
}

function showResult(battle) {
  const panel = el("result-panel");
  panel.classList.remove("hidden");
  const summary = el("result-summary");
  const stats = el("result-stats");
  stats.textContent = "";
  if (!battle.finished || !battle.result) {
    summary.textContent = battle.message || "Бой не завершён.";
    return;
  }
  const result = battle.result;
  const names = {};
  for (const player of battle.players) names[player.playerId] = player.login;
  const winner = result.winnerPlayerId === null ? "ничья" : names[result.winnerPlayerId];
  summary.textContent = outcomeNames[result.outcome] + " · победитель: " + winner + " · рейтинг " + names[result.player1Id] + " " + result.player1RatingBefore + "→" + result.player1RatingAfter + ", " + names[result.player2Id] + " " + result.player2RatingBefore + "→" + result.player2RatingAfter;
  const cells = [
    ["Шагов", result.statistics.steps],
    ["Выполнено приказов", result.statistics.executedOrders],
    ["Отклонено приказов", result.statistics.rejectedOrders],
    ["Выстрелов", result.statistics.rocketsFired],
    ["Сбито кораблей", result.statistics.shipsDisabled],
    ["Кораблей P1", result.statistics.player1SurvivingShips],
    ["Кораблей P2", result.statistics.player2SurvivingShips]
  ];
  for (const cell of cells) {
    const block = document.createElement("div");
    block.className = "stat";
    block.innerHTML = "<span>" + cell[0] + "</span><strong>" + cell[1] + "</strong>";
    stats.appendChild(block);
  }
}

function startReplay(battle) {
  if (state.replayTimer) {
    clearInterval(state.replayTimer);
    state.replayTimer = null;
  }
  el("battle-id").textContent = "#" + battle.matchId;
  if (battle.frames.length > 0) {
    paintBattleSnapshot(battle.frames[battle.frames.length - 1].snapshot);
  }
  el("replay-state").textContent = battle.finished ? "Бой завершён." : (battle.message || "Бой не завершён.");
}

function paint(canvas, snapshot, firstPlayerId) {
  const ctx = canvas.getContext("2d");
  const size = canvas.width;
  const cell = Math.floor(Math.min(size / snapshot.width, size / snapshot.height));
  const offsetX = Math.floor((size - cell * snapshot.width) / 2);
  const offsetY = Math.floor((size - cell * snapshot.height) / 2);
  ctx.clearRect(0, 0, size, size);
  ctx.fillStyle = "#0b1020";
  ctx.fillRect(0, 0, size, size);
  ctx.strokeStyle = "rgba(120, 160, 255, 0.12)";
  ctx.lineWidth = 1;
  for (let x = 0; x <= snapshot.width; x++) {
    ctx.beginPath();
    ctx.moveTo(offsetX + x * cell + 0.5, offsetY);
    ctx.lineTo(offsetX + x * cell + 0.5, offsetY + snapshot.height * cell);
    ctx.stroke();
  }
  for (let y = 0; y <= snapshot.height; y++) {
    ctx.beginPath();
    ctx.moveTo(offsetX, offsetY + y * cell + 0.5);
    ctx.lineTo(offsetX + snapshot.width * cell, offsetY + y * cell + 0.5);
    ctx.stroke();
  }
  for (const rock of snapshot.meteorites) {
    const center = cellCenter(rock.position, cell, offsetX, offsetY);
    ctx.fillStyle = "#9aa7bd";
    ctx.beginPath();
    ctx.arc(center.x, center.y, Math.max(2, cell * 0.28), 0, Math.PI * 2);
    ctx.fill();
  }
  for (const missile of snapshot.missiles) {
    const center = cellCenter(missile.position, cell, offsetX, offsetY);
    ctx.fillStyle = "#ffe066";
    ctx.beginPath();
    ctx.arc(center.x, center.y, Math.max(1.5, cell * 0.14), 0, Math.PI * 2);
    ctx.fill();
    ctx.strokeStyle = missile.ownerPlayerId === firstPlayerId ? "#5ad2ff" : "#ff8a5a";
    ctx.stroke();
  }
  for (const vessel of snapshot.vessels) {
    const center = cellCenter(vessel.position, cell, offsetX, offsetY);
    const radius = Math.max(4, cell * 0.36);
    const color = vessel.isActive ? (vessel.playerId === firstPlayerId ? "#5ad2ff" : "#ff8a5a") : "#5b6478";
    ctx.save();
    ctx.translate(center.x, center.y);
    ctx.rotate(vessel.direction);
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.moveTo(radius, 0);
    ctx.lineTo(-radius * 0.7, radius * 0.7);
    ctx.lineTo(-radius * 0.35, 0);
    ctx.lineTo(-radius * 0.7, -radius * 0.7);
    ctx.closePath();
    ctx.fill();
    if (vessel.isTanker) {
      ctx.strokeStyle = "#ffffff";
      ctx.lineWidth = 1.5;
      ctx.stroke();
    }
    ctx.restore();
    if (cell >= 18) {
      ctx.fillStyle = "rgba(230, 237, 247, 0.75)";
      ctx.font = Math.max(9, Math.floor(cell * 0.28)) + "px system-ui, sans-serif";
      ctx.textAlign = "center";
      ctx.fillText("F" + vessel.fuel + " M" + vessel.missiles, center.x, center.y + cell * 0.42);
    }
  }
}

function cellCenter(position, cell, offsetX, offsetY) {
  return {
    x: offsetX + (position.x + 0.5) * cell,
    y: offsetY + (position.y + 0.5) * cell
  };
}

async function refreshStreams() {
  try {
    const items = (await api("/streams")).filter(function (item) { return item.gameId >= 1000; });
    const list = el("battle-list");
    list.textContent = "";
    el("no-battles").classList.toggle("hidden", items.length > 0);
    if (state.streamId === null && items.length > 0) {
      selectStream(items[0].gameId);
    } else if (state.streamId !== null && !items.some(function (item) { return item.gameId === state.streamId; })) {
      el("stream-state").textContent = "Бой завершён";
    }
    for (const item of items) {
      const li = document.createElement("li");
      li.className = "battle-item" + (item.gameId === state.streamId ? " active" : "");
      const name = item.gameId >= 1000 ? "Арена #" + (item.gameId - 1000) : "Бой #" + item.gameId;
      li.textContent = name + " · шаг " + item.step + " · " + (statusNames[item.status] || item.status);
      li.addEventListener("click", function () { selectStream(item.gameId); });
      list.appendChild(li);
    }
  } catch (error) {
    el("stream-state").textContent = "Сервер недоступен.";
  }
}

function selectStream(gameId) {
  if (state.streamSocket) {
    state.streamSocket.onclose = null;
    state.streamSocket.close();
    state.streamSocket = null;
  }
  state.streamId = gameId;
  const protocol = location.protocol === "https:" ? "wss://" : "ws://";
  el("stream-battle-id").textContent = gameId >= 1000 ? "Арена #" + (gameId - 1000) : "Бой #" + gameId;
  el("stream-state").textContent = "Подключение…";
  state.streamSocket = new WebSocket(protocol + location.host + "/stream?gameId=" + gameId);
  state.streamSocket.onopen = function () { el("stream-state").textContent = "В эфире"; };
  state.streamSocket.onmessage = function (event) {
    const message = JSON.parse(event.data);
    if (message.type !== "battleSnapshot") return;
    el("stream-step").textContent = String(message.step);
    el("stream-status").textContent = statusNames[message.snapshot.status] || message.snapshot.status;
    const first = message.snapshot.vessels.length > 0 ? message.snapshot.vessels[0].playerId : 0;
    paint(el("stream-field"), message.snapshot, first);
  };
  state.streamSocket.onclose = function () { el("stream-state").textContent = "Бой завершён"; };
  state.streamSocket.onerror = function () { el("stream-state").textContent = "Ошибка потока"; };
}

function switchTab(name) {
  for (const button of document.querySelectorAll(".nav-tabs .tab")) {
    button.classList.toggle("active", button.dataset.tab === name);
  }
  for (const section of document.querySelectorAll(".tab-body")) {
    section.classList.add("hidden");
  }
  el("tab-" + name).classList.remove("hidden");
  if (name === "stream") {
    refreshStreams();
    if (!state.streamTimer) state.streamTimer = setInterval(refreshStreams, 1000);
  } else if (state.streamTimer) {
    clearInterval(state.streamTimer);
    state.streamTimer = null;
  }
}

function bindEvents() {
  el("tab-login").addEventListener("click", function () { setAuthMode("login"); });
  el("tab-register").addEventListener("click", function () { setAuthMode("register"); });
  el("auth-form").addEventListener("submit", submitAuth);
  el("logout").addEventListener("click", logout);
  el("upload-program").addEventListener("click", uploadProgram);
  el("start-battle").addEventListener("click", startBattle);
  el("cancel-search").addEventListener("click", cancelSearch);
  el("program-select").addEventListener("change", function (event) {
    const value = event.target.value;
    state.selectedVersion = value ? Number(value) : null;
  });
  for (const button of document.querySelectorAll(".nav-tabs .tab")) {
    button.addEventListener("click", function () { switchTab(button.dataset.tab); });
  }
}

async function boot() {
  bindEvents();
  if (!state.token) return;
  try {
    await enterApp();
    el("tab-stream").classList.add("hidden");
  } catch (error) {
    logout();
  }
}

boot();
