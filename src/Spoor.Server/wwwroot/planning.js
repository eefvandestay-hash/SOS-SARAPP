"use strict";
// ---------------------------------------------------------------------------
// SPOOR commandopost: plannen. Sectoren tekenen, teams, opdrachten, beoordelen.
// Alle wijzigingen gaan via dezelfde sync-API als de app (POST api/sync/push),
// zodat de server ook hier conflicten oplost en telefoons alles vanzelf ophalen.
// Gebruikt globale variabelen uit index.html: api, overview, currentOp, refresh, map, NL, esc, $.
// ---------------------------------------------------------------------------

const EMPTY_GUID = "00000000-0000-0000-0000-000000000000";

const ENTITY = {
  Segment: "Segment", Team: "Team", TeamMembership: "TeamMembership",
  Assignment: "Assignment", Clue: "Clue", LogEntry: "LogEntry", CheckPoint: "CheckPoint",
};

/** Eén of meer records opslaan. Geeft per record het resultaat; gooit bij weigering. */
async function save(items) {
  const now = new Date().toISOString();
  const changes = items.map(({ type, entity, baseRevision }) => {
    entity.updatedAt = now;
    entity.createdAt ??= now;
    entity.revision ??= 1;
    return {
      entityType: type,
      entityId: entity.id,
      operationId: entity.operationId ?? null,
      baseRevision: baseRevision ?? 0,
      kind: entity.isDeleted ? "Delete" : "Upsert",
      payloadJson: JSON.stringify(entity),
      clientUpdatedAt: now,
    };
  });
  const res = await api("api/sync/push", {
    method: "POST",
    body: JSON.stringify({ deviceId: EMPTY_GUID, memberId: EMPTY_GUID, appVersion: "dashboard", changes, trackPoints: [] }),
  });
  const rejected = res.results.filter(r => r.status === "Rejected" || r.status === "RetryLater");
  if (rejected.length) throw new Error(rejected.map(r => r.reason || r.status).join("; "));
  return res.results;
}

/** Bestaand record bijwerken: kopie uit het overzicht, met de revisie als basis. */
function edit(entity, changes) {
  const copy = structuredClone(entity);
  Object.assign(copy, changes);
  return { entity: copy, baseRevision: entity.revision };
}

function newEntity(fields) {
  return { id: crypto.randomUUID(), operationId: currentOp, revision: 1, isDeleted: false, ...fields };
}

function log(message, related) {
  return {
    type: ENTITY.LogEntry,
    entity: newEntity({ timestamp: new Date().toISOString(), category: "Operation", message,
      relatedEntityType: related?.type ?? null, relatedEntityId: related?.id ?? null }),
  };
}

async function run(action) {
  try {
    await action();
    await refresh();
  } catch (err) {
    alert("Opslaan mislukt: " + err.message);
  }
}

// ---------------------------------------------------------------------------
// Dialoog
// ---------------------------------------------------------------------------

/**
 * Toon een formulier. fields: [{ name, label, type: text|number|select|textarea|color, value, options:[[v,t]], min, max, step }]
 * Geeft een object met de ingevulde waarden, of null bij annuleren.
 */
function ask(title, fields, okText = "Opslaan") {
  const dlg = $("#dlg"), form = $("#dlgForm");
  form.innerHTML = `<h3>${esc(title)}</h3>` + fields.map(f => {
    const id = `f_${f.name}`;
    const attrs = `id="${id}" name="${f.name}" ${f.required ? "required" : ""}`;
    let input;
    if (f.type === "select")
      input = `<select ${attrs}>${f.options.map(([v, t]) => `<option value="${esc(v)}" ${String(v) === String(f.value) ? "selected" : ""}>${esc(t)}</option>`).join("")}</select>`;
    else if (f.type === "textarea")
      input = `<textarea ${attrs}>${esc(f.value ?? "")}</textarea>`;
    else
      input = `<input type="${f.type || "text"}" ${attrs} value="${esc(f.value ?? "")}" ${f.min != null ? `min="${f.min}"` : ""} ${f.max != null ? `max="${f.max}"` : ""} ${f.step != null ? `step="${f.step}"` : ""}>`;
    return `<label for="${id}">${esc(f.label)}${input}</label>`;
  }).join("") + `<div class="buttons"><button type="button" class="secondary" value="cancel" id="dlgCancel">Annuleren</button><button type="submit" value="ok">${esc(okText)}</button></div>`;

  return new Promise(resolve => {
    const done = (result) => { dlg.close(); resolve(result); };
    $("#dlgCancel").onclick = () => done(null);
    dlg.oncancel = (e) => { e.preventDefault(); done(null); };
    form.onsubmit = (e) => {
      e.preventDefault();
      const data = Object.fromEntries(new FormData(form).entries());
      for (const f of fields) if (f.type === "number" && data[f.name] !== undefined && data[f.name] !== "") data[f.name] = Number(data[f.name]);
      done(data);
    };
    dlg.showModal();
    form.querySelector("input, select, textarea")?.focus();
  });
}

const terrainOptions = () => Object.entries(NL.terrain);
const methodOptions = () => Object.entries(NL.method);

function nextCode(prefix, existing, pad = 2) {
  let n = 1;
  const used = new Set(existing);
  while (used.has(`${prefix}${String(n).padStart(pad, "0")}`)) n++;
  return `${prefix}${String(n).padStart(pad, "0")}`;
}

// ---------------------------------------------------------------------------
// Sector tekenen
// ---------------------------------------------------------------------------

let drawing = null; // { points: [LatLng], line, markers, bar }

const DrawControl = L.Control.extend({
  options: { position: "topleft" },
  onAdd() {
    const box = L.DomUtil.create("div", "leaflet-bar");
    box.innerHTML = `<button class="map-tool" title="Sector tekenen" style="padding:6px 10px">✏️ Sector tekenen</button>`;
    L.DomEvent.disableClickPropagation(box);
    box.querySelector("button").onclick = startDrawing;
    return box;
  },
});

function startDrawing() {
  if (!currentOp) { alert("Kies eerst een zoekactie."); return; }
  if (drawing) return;
  map.closePopup();
  const bar = L.control({ position: "topright" });
  bar.onAdd = () => {
    const div = L.DomUtil.create("div", "draw-bar");
    div.innerHTML = `<span id="drawHint">Klik de hoekpunten van de sector op de kaart</span>
      <button class="small secondary" id="drawUndo">Punt terug</button>
      <button class="small" id="drawDone">Klaar</button>
      <button class="small danger" id="drawCancel">Annuleren</button>`;
    L.DomEvent.disableClickPropagation(div);
    return div;
  };
  bar.addTo(map);
  drawing = { points: [], line: L.polyline([], { color: "#f57c00", dashArray: "6 6", weight: 3 }).addTo(map), markers: L.layerGroup().addTo(map), bar };
  map.getContainer().style.cursor = "crosshair";
  map.doubleClickZoom.disable();
  map.on("click", addDrawPoint);
  $("#drawUndo").onclick = () => { drawing.points.pop(); redrawSketch(); };
  $("#drawCancel").onclick = stopDrawing;
  $("#drawDone").onclick = finishDrawing;
}

function addDrawPoint(e) {
  drawing.points.push(e.latlng);
  redrawSketch();
}

function redrawSketch() {
  const pts = drawing.points;
  drawing.line.setLatLngs(pts.length > 2 ? [...pts, pts[0]] : pts);
  drawing.markers.clearLayers();
  pts.forEach(p => L.circleMarker(p, { radius: 4, color: "#f57c00", fillColor: "#fff", fillOpacity: 1, weight: 2 }).addTo(drawing.markers));
  $("#drawHint").textContent = pts.length < 3
    ? `Klik de hoekpunten van de sector op de kaart (${pts.length}/3)`
    : `${pts.length} punten · ${areaHa(pts.map(p => ({ latitude: p.lat, longitude: p.lng }))).toFixed(1)} ha`;
}

function stopDrawing() {
  if (!drawing) return;
  map.off("click", addDrawPoint);
  map.doubleClickZoom.enable();
  map.removeLayer(drawing.line);
  map.removeLayer(drawing.markers);
  drawing.bar.remove();
  map.getContainer().style.cursor = "";
  drawing = null;
}

async function finishDrawing() {
  if (drawing.points.length < 3) { alert("Een sector heeft minstens 3 hoekpunten."); return; }
  const boundary = drawing.points.map(p => ({ latitude: +p.lat.toFixed(7), longitude: +p.lng.toFixed(7) }));
  const codes = overview.segments.map(s => s.code);
  const data = await ask("Nieuwe sector", [
    { name: "code", label: "Code (zoals over de portofoon)", value: nextCode("S", codes, 1), required: true },
    { name: "name", label: "Omschrijving (optioneel)", value: "" },
    { name: "terrain", label: "Terrein", type: "select", options: terrainOptions(), value: "Forest" },
    { name: "poa", label: "Kans dat de vermiste hier is (POA, %)", type: "number", min: 0, max: 100, step: 1, value: 10 },
    { name: "priority", label: "Prioriteit (1 = hoogst)", type: "number", min: 1, max: 5, step: 1, value: 2 },
  ]);
  if (!data) return;
  stopDrawing();
  await run(async () => {
    const seg = newEntity({
      code: data.code.trim(), name: data.name.trim() || null, boundary, terrain: data.terrain,
      probabilityOfArea: (data.poa || 0) / 100, cumulativePod: 0, priority: data.priority || 3, status: "Planned",
    });
    await save([{ type: ENTITY.Segment, entity: seg }, log(`Sector ${seg.code} getekend`, { type: ENTITY.Segment, id: seg.id })]);
  });
}

// ---------------------------------------------------------------------------
// Acties (klikken in popups en panelen)
// ---------------------------------------------------------------------------

const find = (list, id) => overview[list].find(x => x.id === id);

const actions = {
  async "edit-segment"(id) {
    const s = find("segments", id);
    const data = await ask(`Sector ${s.code} bewerken`, [
      { name: "code", label: "Code", value: s.code, required: true },
      { name: "name", label: "Omschrijving", value: s.name ?? "" },
      { name: "terrain", label: "Terrein", type: "select", options: terrainOptions(), value: s.terrain },
      { name: "poa", label: "POA (%)", type: "number", min: 0, max: 100, step: 1, value: Math.round(s.probabilityOfArea * 100) },
      { name: "pod", label: "Cumulatieve POD (%)", type: "number", min: 0, max: 100, step: 1, value: Math.round(s.cumulativePod * 100) },
      { name: "priority", label: "Prioriteit", type: "number", min: 1, max: 5, step: 1, value: s.priority },
    ]);
    if (!data) return;
    await run(() => save([edit(s, {
      code: data.code.trim(), name: data.name.trim() || null, terrain: data.terrain,
      probabilityOfArea: data.poa / 100, cumulativePod: data.pod / 100, priority: data.priority,
    })].map(x => ({ type: ENTITY.Segment, ...x }))));
  },

  async "delete-segment"(id) {
    const s = find("segments", id);
    const open = overview.assignments.filter(a => a.segmentId === id && !["Completed", "Debriefed", "Cancelled"].includes(a.status));
    if (open.length) { alert(`Sector ${s.code} heeft nog ${open.length} lopende opdracht(en). Trek die eerst in.`); return; }
    if (!confirm(`Sector ${s.code} verwijderen?`)) return;
    await run(() => save([{ type: ENTITY.Segment, ...edit(s, { isDeleted: true }) }, log(`Sector ${s.code} verwijderd`)]));
  },

  async assign(segmentId) {
    if (!overview.segments.length) { alert("Teken eerst een sector op de kaart."); return; }
    if (!overview.teams.length) { alert("Maak eerst een team aan (tabblad Teams)."); return; }
    map.closePopup();
    const data = await ask("Nieuwe opdracht", [
      { name: "segmentId", label: "Sector", type: "select", options: overview.segments.map(s => [s.id, `${s.code}${s.name ? " · " + s.name : ""}`]), value: segmentId ?? overview.segments[0].id },
      { name: "teamId", label: "Team", type: "select", options: overview.teams.map(t => [t.id, t.callsign]), value: overview.teams[0].id },
      { name: "method", label: "Methode", type: "select", options: methodOptions(), value: "LineSearch" },
      { name: "spacing", label: "Onderlinge afstand (m)", type: "number", min: 1, max: 200, step: 1, value: overview.operation.defaultSpacingMeters || 10 },
      { name: "instructions", label: "Instructies voor het team", type: "textarea", value: "" },
    ], "Uitgeven");
    if (!data) return;
    await run(async () => {
      const seg = find("segments", data.segmentId), team = find("teams", data.teamId);
      const a = newEntity({
        code: nextCode("OPD-", overview.assignments.map(x => x.code)),
        segmentId: data.segmentId, teamId: data.teamId, method: data.method, plannedSpacingMeters: data.spacing,
        instructions: data.instructions.trim() || null, status: "Issued", issuedAt: new Date().toISOString(),
      });
      const items = [{ type: ENTITY.Assignment, entity: a }, log(`${a.code} uitgegeven aan ${team.callsign}: sector ${seg.code}`, { type: ENTITY.Assignment, id: a.id })];
      if (seg.status === "Planned" || seg.status === "Draft") items.unshift({ type: ENTITY.Segment, ...edit(seg, { status: "Assigned" }) });
      await save(items);
    });
  },

  async "edit-assignment"(id) {
    const a = find("assignments", id);
    const data = await ask(`${a.code} bewerken`, [
      { name: "teamId", label: "Team", type: "select", options: overview.teams.map(t => [t.id, t.callsign]), value: a.teamId },
      { name: "method", label: "Methode", type: "select", options: methodOptions(), value: a.method },
      { name: "spacing", label: "Onderlinge afstand (m)", type: "number", min: 1, max: 200, step: 1, value: a.plannedSpacingMeters },
      { name: "instructions", label: "Instructies", type: "textarea", value: a.instructions ?? "" },
    ]);
    if (!data) return;
    await run(() => save([{ type: ENTITY.Assignment, ...edit(a, {
      teamId: data.teamId, method: data.method, plannedSpacingMeters: data.spacing, instructions: data.instructions.trim() || null,
    }) }, log(`${a.code} aangepast`, { type: ENTITY.Assignment, id: a.id })]));
  },

  async "cancel-assignment"(id) {
    const a = find("assignments", id);
    if (!confirm(`${a.code} intrekken? Het team ziet de opdracht als "Ingetrokken". Zoekwerk dat al gedaan is blijft bewaard.`)) return;
    await run(() => save([{ type: ENTITY.Assignment, ...edit(a, { status: "Cancelled" }) }, log(`${a.code} ingetrokken`, { type: ENTITY.Assignment, id: a.id })]));
  },

  async "debrief-assignment"(id) {
    const a = find("assignments", id);
    const seg = find("segments", a.segmentId);
    const data = await ask(`Debriefing ${a.code}`, [
      { name: "pod", label: "POD van deze opdracht (%)", type: "number", min: 0, max: 100, step: 1, value: a.estimatedPod != null ? Math.round(a.estimatedPod * 100) : (a.reportedCoveragePercent ?? 50) },
      { name: "notes", label: "Notities debriefing", type: "textarea", value: a.debriefNotes ?? "" },
    ], "Verwerken");
    if (!data) return;
    await run(async () => {
      const pod = data.pod / 100;
      const items = [{ type: ENTITY.Assignment, ...edit(a, { status: "Debriefed", estimatedPod: pod, debriefNotes: data.notes.trim() || null }) }];
      if (seg) {
        // Cumulatieve POD: 1 − (1 − oud)(1 − nieuw)
        const cum = 1 - (1 - (seg.cumulativePod || 0)) * (1 - pod);
        items.push({ type: ENTITY.Segment, ...edit(seg, { cumulativePod: cum, status: cum >= 0.8 ? "Closed" : "Searched" }) });
      }
      items.push(log(`${a.code} gedebrieft, POD ${data.pod}%${seg ? `, sector ${seg.code} nu ${Math.round((1 - (1 - (seg.cumulativePod || 0)) * (1 - pod)) * 100)}%` : ""}`));
      await save(items);
    });
  },

  async "new-team"() {
    const colours = ["#1E88E5", "#8E24AA", "#43A047", "#F4511E", "#00ACC1", "#FDD835", "#6D4C41", "#D81B60"];
    const data = await ask("Nieuw team", [
      { name: "callsign", label: "Naam / roepnaam", value: `Team ${["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel"][overview.teams.length] ?? overview.teams.length + 1}`, required: true },
      { name: "type", label: "Soort", type: "select", options: [["Foot", "Te voet"], ["K9", "Speurhond"], ["Drone", "Drone"], ["Bicycle", "Fiets"], ["Vehicle", "Voertuig"], ["Boat", "Boot"], ["Mounted", "Te paard"]], value: "Foot" },
      { name: "colour", label: "Kleur op de kaart", type: "color", value: colours[overview.teams.length % colours.length] },
    ]);
    if (!data) return;
    await run(async () => {
      const t = newEntity({ callsign: data.callsign.trim(), type: data.type, colourHex: data.colour.toUpperCase(), isDisbanded: false });
      await save([{ type: ENTITY.Team, entity: t }, log(`${t.callsign} aangemaakt`)]);
    });
  },

  async "move-member"(memberId, el) {
    el.blur(); // anders blijft het paneel 'bezet' en ververst het niet
    const teamId = el.value || null;
    const m = find("members", memberId);
    await run(async () => {
      const now = new Date().toISOString();
      const items = overview.memberships
        .filter(ms => ms.memberId === memberId && !ms.leftAt)
        .map(ms => ({ type: ENTITY.TeamMembership, ...edit(ms, { leftAt: now }) }));
      if (teamId) items.push({ type: ENTITY.TeamMembership, entity: newEntity({ teamId, memberId, joinedAt: now }) });
      const team = teamId ? find("teams", teamId) : null;
      items.push(log(`${m.displayName} ${team ? "naar " + team.callsign : "uit team gehaald"}`));
      await save(items);
    });
  },

  async "check-team"(id, el) {
    el.blur();
    const c = find("checkPoints", id);
    const teamId = el.value || null;
    const team = teamId ? find("teams", teamId) : null;
    await run(() => save([{ type: ENTITY.CheckPoint, ...edit(c, { assignedTeamId: teamId, status: teamId ? (c.status === "Open" ? "Assigned" : c.status) : "Open" }) },
      log(`Controlepunt ${c.code} ${team ? "naar " + team.callsign : "zonder team"}`, { type: ENTITY.CheckPoint, id: c.id })]));
  },

  async "check-dismiss"(id) {
    const c = find("checkPoints", id);
    const data = await ask(`Controlepunt ${c.code} laten vervallen?`, [
      { name: "reason", label: "Reden (optioneel)", value: "", placeholder: "Bijv. dubbel, rode auto op parkeerplaats" },
    ], "Vervalt");
    if (!data) return;
    await run(() => save([{ type: ENTITY.CheckPoint, ...edit(c, { status: "Dismissed", resultNotes: data.reason?.trim() || null }) },
      log(`Controlepunt ${c.code} vervallen${data.reason?.trim() ? ": " + data.reason.trim() : ""}`, { type: ENTITY.CheckPoint, id: c.id })]));
  },

  async "clue-status"(id, el) {
    el.blur();
    const c = find("clues", id);
    await run(() => save([{ type: ENTITY.Clue, ...edit(c, { status: el.value }) },
      log(`Waarneming ${c.code}: ${NL.clueStatus[el.value] ?? el.value}`, { type: ENTITY.Clue, id: c.id })]));
  },
};

// Klikken (knoppen) en wijzigen (keuzelijsten), ook in kaartpopups.
document.addEventListener("click", (e) => {
  const btn = e.target.closest("button[data-act]");
  if (btn && actions[btn.dataset.act]) { e.preventDefault(); actions[btn.dataset.act](btn.dataset.id || null, btn); }
});
// Kleurscan-export importeren (GPX/KML/CSV/JSON).
document.addEventListener("change", async (e) => {
  if (e.target.id !== "checkFile" || !e.target.files.length) return;
  const file = e.target.files[0];
  e.target.value = "";
  await run(async () => {
    const res = await api(`api/operations/${currentOp}/checkpoints/import?name=${encodeURIComponent(file.name)}`,
      { method: "POST", body: await file.text(), headers: { "Content-Type": "text/plain" } });
    alert(`${res.created} punt(en) toegevoegd, waarvan ${res.assignedToTeam} direct aan een team gegeven.` +
      (res.skipped ? `\n${res.skipped} dubbel of ongeldig overgeslagen.` : "") +
      (res.created - res.assignedToTeam > 0 ? `\n\nPunten zonder team: kies in het tabblad Punten een team.` : ""));
  });
});

document.addEventListener("change", (e) => {
  const sel = e.target.closest("select[data-act]");
  if (sel && actions[sel.dataset.act]) actions[sel.dataset.act](sel.dataset.id, sel);
});

// Tekenknop toevoegen zodra de kaart er is.
(function waitForMap() {
  if (typeof map !== "undefined" && map) new DrawControl().addTo(map);
  else setTimeout(waitForMap, 200);
})();
