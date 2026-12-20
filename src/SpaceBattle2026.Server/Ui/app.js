"use strict";

const els = {
  list: document.getElementById("battle-list"),
  empty: document.getElementById("no-battles"),
  battleId: document.getElementById("battle-id"),
  step: document.getElementById("step"),
  status: document.getElementById("status"),
  winner: document.getElementById("winner"),
  players: document.getElementById("players"),
  streamState: document.getElementById("stream-state"),
  canvas: document.getElementById("field")
};

const ctx = els.canvas.getContext("2d");
const statusNames = { InProgress: "Идёт бой", Won: "Победа", Draw: "Ничья" };
let battles = [];
let current = null;
let currentId = null;
let socket = null;
let snapshot = null;

function refresh() {
  fetch("/streams")
    .then(function (response) { return response.json(); })
    .then(function (items) {
      battles = items;
      if (currentId === null && items.length > 0) {
        selectBattle(items[0].gameId);
        return;
      }
      if (currentId !== null) {
        const info = items.find(function (item) { return item.gameId === currentId; });
        if (info) {
          current = info;
          renderInfo();
        }
      }
      renderList();
    })
    .catch(function () { els.streamState.textContent = "Сервер недоступен"; });
}

function renderList() {
  els.list.textContent = "";
  els.empty.classList.toggle("hidden", battles.length > 0);
  for (const item of battles) {
    const li = document.createElement("li");
    li.className = "battle-item" + (item.gameId === currentId ? " active" : "");

    const line = document.createElement("div");
    line.className = "battle-line";
    const title = document.createElement("span");
    title.className = "battle-title";
    title.textContent = "Бой #" + item.gameId;
    const badge = document.createElement("span");
    badge.className = "badge " + item.status;
    badge.textContent = statusNames[item.status] || item.status;
    line.appendChild(title);
    line.appendChild(badge);

    const meta = document.createElement("div");
    meta.className = "battle-meta";
    meta.textContent = "шаг " + item.step + " · игроки " + item.firstPlayerId + " и " + item.secondPlayerId;

    li.appendChild(line);
    li.appendChild(meta);
    li.addEventListener("click", function () { selectBattle(item.gameId); });
    els.list.appendChild(li);
  }
}

function selectBattle(id) {
  if (socket) {
    socket.onclose = null;
    socket.close();
    socket = null;
  }
  currentId = id;
  current = battles.find(function (item) { return item.gameId === id; }) || null;
  snapshot = null;
  renderList();
  renderInfo();
  connect(id);
}

function connect(id) {
  const protocol = location.protocol === "https:" ? "wss://" : "ws://";
  els.streamState.textContent = "Подключение…";
  socket = new WebSocket(protocol + location.host + "/stream?gameId=" + id);
  socket.onopen = function () { els.streamState.textContent = "В эфире"; };
  socket.onmessage = function (event) {
    const message = JSON.parse(event.data);
    if (message.type !== "battleSnapshot" || currentId !== id) return;
    if (current) current.step = message.step;
    snapshot = message.snapshot;
    renderInfo();
    draw(snapshot);
  };
  socket.onclose = function () {
    if (currentId === id) els.streamState.textContent = "Поток закрыт";
  };
  socket.onerror = function () { els.streamState.textContent = "Ошибка потока"; };
}

function renderInfo() {
  els.battleId.textContent = currentId === null ? "—" : "#" + currentId;
  els.step.textContent = current ? String(current.step) : "—";
  const status = snapshot ? snapshot.status : current ? current.status : null;
  els.status.textContent = status ? statusNames[status] || status : "—";
  const winner = snapshot ? snapshot.winnerPlayerId : current ? current.winnerPlayerId : null;
  els.winner.textContent = winner === null || winner === undefined ? "—" : "Игрок " + winner;
  renderPlayers();
}

function renderPlayers() {
  els.players.textContent = "";
  if (!snapshot) {
    const wait = document.createElement("p");
    wait.className = "hint";
    wait.textContent = "Ожидание снимка…";
    els.players.appendChild(wait);
    return;
  }
  const ids = [];
  for (const vessel of snapshot.vessels) {
    if (ids.indexOf(vessel.playerId) < 0) ids.push(vessel.playerId);
  }
  ids.sort(function (a, b) { return a - b; });
  for (const id of ids) {
    const vessels = snapshot.vessels.filter(function (vessel) { return vessel.playerId === id; });
    const active = vessels.filter(function (vessel) { return vessel.isActive; }).length;
    const fuel = vessels.reduce(function (sum, vessel) { return sum + vessel.fuel; }, 0);
    const missiles = vessels.reduce(function (sum, vessel) { return sum + vessel.missiles; }, 0);
    const card = document.createElement("div");
    card.className = "player-card " + (current && current.firstPlayerId === id ? "p1" : "p2");
    const name = document.createElement("strong");
    name.textContent = "Игрок " + id;
    const stats = document.createElement("div");
    stats.className = "stats";
    stats.textContent = "кораблей: " + active + "/" + vessels.length + " · топливо: " + fuel + " · снаряды: " + missiles;
    card.appendChild(name);
    card.appendChild(stats);
    els.players.appendChild(card);
  }
}

function draw(state) {
  const size = els.canvas.width;
  const cell = Math.floor(Math.min(size / state.width, size / state.height));
  const offsetX = Math.floor((size - cell * state.width) / 2);
  const offsetY = Math.floor((size - cell * state.height) / 2);

  ctx.clearRect(0, 0, size, size);
  ctx.fillStyle = "#0b1020";
  ctx.fillRect(0, 0, size, size);
  ctx.strokeStyle = "rgba(120, 160, 255, 0.12)";
  ctx.lineWidth = 1;
  for (let x = 0; x <= state.width; x++) {
    ctx.beginPath();
    ctx.moveTo(offsetX + x * cell + 0.5, offsetY);
    ctx.lineTo(offsetX + x * cell + 0.5, offsetY + state.height * cell);
    ctx.stroke();
  }
  for (let y = 0; y <= state.height; y++) {
    ctx.beginPath();
    ctx.moveTo(offsetX, offsetY + y * cell + 0.5);
    ctx.lineTo(offsetX + state.width * cell, offsetY + y * cell + 0.5);
    ctx.stroke();
  }

  for (const rock of state.meteorites) {
    drawMeteorite(rock, cell, offsetX, offsetY);
  }
  for (const missile of state.missiles) {
    drawMissile(missile, cell, offsetX, offsetY, state);
  }
  for (const vessel of state.vessels) {
    drawVessel(vessel, cell, offsetX, offsetY, state);
  }
}

function cellCenter(position, cell, offsetX, offsetY) {
  return {
    x: offsetX + (position.x + 0.5) * cell,
    y: offsetY + (position.y + 0.5) * cell
  };
}

function playerColor(playerId, state) {
  const first = current ? current.firstPlayerId : state.vessels.length > 0 ? state.vessels[0].playerId : 0;
  return playerId === first ? "#5ad2ff" : "#ff8a5a";
}

function drawMeteorite(rock, cell, offsetX, offsetY) {
  const center = cellCenter(rock.position, cell, offsetX, offsetY);
  const radius = Math.max(2, cell * 0.28);
  ctx.fillStyle = "#9aa7bd";
  ctx.beginPath();
  ctx.arc(center.x, center.y, radius, 0, Math.PI * 2);
  ctx.fill();
}

function drawMissile(missile, cell, offsetX, offsetY, state) {
  const center = cellCenter(missile.position, cell, offsetX, offsetY);
  ctx.fillStyle = "#ffe066";
  ctx.beginPath();
  ctx.arc(center.x, center.y, Math.max(1.5, cell * 0.14), 0, Math.PI * 2);
  ctx.fill();
  ctx.strokeStyle = playerColor(missile.ownerPlayerId, state);
  ctx.lineWidth = 1;
  ctx.stroke();
}

function drawVessel(vessel, cell, offsetX, offsetY, state) {
  const center = cellCenter(vessel.position, cell, offsetX, offsetY);
  const radius = Math.max(4, cell * 0.36);
  const color = vessel.isActive ? playerColor(vessel.playerId, state) : "#5b6478";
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

refresh();
renderInfo();
setInterval(refresh, 4000);
