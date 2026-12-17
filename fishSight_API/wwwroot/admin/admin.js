// FinSnap admin page: reviewing photos and managing accounts. Talks to the same server's
// /api/auth and /api/admin endpoints.
// Text from users (notes, names) is only ever set with textContent, never as HTML.
"use strict";

const SESSION_KEY = "finsnap.admin.session";
const PAGE_SIZE = 24;

const VIEWS = {
  identify: "Photos the app couldn't recognize (Drive: Unrecognized Images). Choose the species to move a photo to Recognized Images/<species>.",
  samples: "Photos of species the app recognized (Drive: Recognized Images/<species>). Confirm the species, or choose the right one to move it.",
  reviewed: "Photos an admin has answered. Identified ones are in Recognized Images/<species>; ones nobody could identify stay in Unrecognized Images.",
  rejected: "Photos that can't be used (Drive: Rejected). Open one to move it back if it was rejected by mistake.",
};

const $ = (id) => document.getElementById(id);

const state = {
  session: loadSession(),     // { accessToken, refreshToken, user }
  view: "identify",
  items: [],
  total: 0,
  page: 0,
  species: [],                // [{ id, name, scientificName }]
  speciesByLabel: new Map(),
  photoUrls: new Map(),       // submission id -> object URL
  current: -1,                // index in items of the open photo
  refreshing: null,
  section: "photos",
  users: [],
  userDialog: null,           // { mode: "add" } or { mode: "password", user }
};

// ---------- Session and API ----------

function loadSession() {
  try { return JSON.parse(sessionStorage.getItem(SESSION_KEY)); } catch { return null; }
}

function saveSession(session) {
  state.session = session;
  if (session) sessionStorage.setItem(SESSION_KEY, JSON.stringify(session));
  else sessionStorage.removeItem(SESSION_KEY);
}

async function api(path, options = {}, retry = true) {
  const headers = { ...(options.headers || {}) };
  if (state.session) headers.Authorization = `Bearer ${state.session.accessToken}`;
  if (options.body && !(options.body instanceof FormData)) headers["Content-Type"] = "application/json";

  let response;
  try {
    response = await fetch(path, { ...options, headers });
  } catch {
    throw new Error("Can't reach the FinSnap server. Check your connection.");
  }

  if (response.status === 401 && retry && state.session && await refreshSession()) {
    return api(path, options, false);
  }
  if (response.status === 401) {
    signedOut("Your session ended. Please sign in again.");
    throw new Error("Signed out");
  }
  if (!response.ok) {
    let message = `The server answered ${response.status}.`;
    try { message = (await response.json()).message || message; } catch { /* not JSON */ }
    throw new Error(message);
  }
  return response;
}

// One refresh at a time: the server ends all sessions if a refresh token is used twice.
function refreshSession() {
  if (!state.refreshing) {
    state.refreshing = (async () => {
      try {
        const response = await fetch("/api/auth/refresh", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ refreshToken: state.session.refreshToken }),
        });
        if (!response.ok) return false;
        const auth = await response.json();
        saveSession({ accessToken: auth.accessToken, refreshToken: auth.refreshToken, user: auth.user });
        return true;
      } catch {
        return false;
      } finally {
        setTimeout(() => { state.refreshing = null; }, 0);
      }
    })();
  }
  return state.refreshing;
}

// ---------- Sign in / out ----------

async function signIn(event) {
  event.preventDefault();
  const email = $("email").value.trim();
  const password = $("password").value;
  const error = $("signin-error");
  error.hidden = true;
  if (!email || !password) return showError(error, "Enter your email and password.");

  const button = $("signin-button");
  button.disabled = true;
  button.textContent = "Signing in…";
  try {
    const response = await fetch("/api/auth/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ email, password }),
    });
    if (response.status === 429) return showError(error, "Too many attempts. Wait a minute and try again.");
    if (!response.ok) return showError(error, "Wrong email or password.");

    const auth = await response.json();
    if (!auth.user.isAdmin) {
      await fetch("/api/auth/logout", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ refreshToken: auth.refreshToken }),
      }).catch(() => {});
      return showError(error, "This account isn't an admin. Ask a FinSnap administrator to run `user promote` for it.");
    }
    saveSession({ accessToken: auth.accessToken, refreshToken: auth.refreshToken, user: auth.user });
    $("password").value = "";
    await start();
  } catch {
    showError(error, "Can't reach the FinSnap server. Check your connection.");
  } finally {
    button.disabled = false;
    button.textContent = "Sign in";
  }
}

async function signOut() {
  const session = state.session;
  if (session) {
    fetch("/api/auth/logout", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken: session.refreshToken }),
    }).catch(() => {});
  }
  signedOut();
}

function signedOut(message) {
  saveSession(null);
  if ($("detail").open) $("detail").close();
  if ($("user-dialog").open) $("user-dialog").close();
  state.users = [];
  for (const url of state.photoUrls.values()) URL.revokeObjectURL(url);
  state.photoUrls.clear();
  $("app").hidden = true;
  $("signin").hidden = false;
  const error = $("signin-error");
  if (message) showError(error, message); else error.hidden = true;
  $("email").focus();
}

// ---------- Lists ----------

async function start() {
  $("signin").hidden = true;
  $("app").hidden = false;
  $("user-name").textContent = state.session.user.displayName || state.session.user.email;
  state.view = "identify";
  loadSpecies();
  showSection("photos");
}

async function loadSummary() {
  try {
    const summary = await (await api("/api/admin/summary")).json();
    document.querySelectorAll("[data-count]").forEach((el) => { el.textContent = summary[el.dataset.count]; });

    const banner = $("drive-banner");
    if (!summary.driveTarget) {
      banner.textContent = "Google Drive isn't set up on the server, so photos aren't copied to Drive yet. Reviews are still saved.";
    } else if (summary.driveFailing > 0) {
      banner.textContent = `${summary.driveFailing} photo(s) couldn't be updated in Google Drive; the server keeps retrying. ` +
        "If this lasts, an administrator should run `drive status` on the server.";
    } else if (summary.driveWaiting > 0) {
      banner.textContent = `${summary.driveWaiting} photo(s) waiting to be copied or moved in Google Drive.`;
    }
    banner.hidden = !(!summary.driveTarget || summary.driveFailing > 0 || summary.driveWaiting > 0);
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  }
}

async function loadSpecies() {
  try {
    state.species = await (await api("/api/admin/species")).json();
    state.speciesByLabel = new Map(state.species.map((s) => [speciesLabel(s), s]));
    const list = $("species-list");
    list.replaceChildren(...state.species.map((s) => {
      const option = document.createElement("option");
      option.value = speciesLabel(s);
      return option;
    }));
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  }
}

const speciesLabel = (s) => `${s.name} (${s.scientificName})`;

async function loadView(view, append = false) {
  state.view = view;
  if (!append) {
    state.items = [];
    state.page = 0;
    $("grid").replaceChildren(...Array.from({ length: 4 }, skeletonCard));
    $("empty").hidden = true;
  }
  document.querySelectorAll(".tabs button").forEach((tab) => {
    tab.setAttribute("aria-selected", String(tab.dataset.view === view));
  });
  $("view-hint").textContent = VIEWS[view];

  const more = $("load-more");
  more.disabled = true;
  try {
    const page = state.page + 1;
    const data = await (await api(`/api/admin/submissions?view=${view}&page=${page}&pageSize=${PAGE_SIZE}`)).json();
    if (state.view !== view) return; // switched tabs meanwhile
    state.page = page;
    state.total = data.total;
    state.items.push(...data.items);
    renderGrid();
  } catch (e) {
    if (e.message !== "Signed out") {
      $("grid").replaceChildren();
      toast(e.message, true);
    }
  } finally {
    more.disabled = false;
  }
}

function renderGrid() {
  const grid = $("grid");
  grid.replaceChildren(...state.items.map(card));
  $("empty").hidden = state.items.length > 0;
  $("load-more").hidden = state.items.length >= state.total;
}

function skeletonCard() {
  const el = document.createElement("div");
  el.className = "card skeleton";
  el.innerHTML = '<div class="thumb"></div><div class="card-body"><div class="line w60"></div><div class="line w85"></div></div>';
  return el;
}

function card(item, index) {
  const el = document.createElement("button");
  el.type = "button";
  el.className = "card";
  el.setAttribute("aria-label", `Photo ${item.id} from ${item.sender.name}`);
  el.addEventListener("click", () => openDetail(index));

  const thumb = document.createElement("div");
  thumb.className = "thumb";
  const img = document.createElement("img");
  img.alt = "";
  thumb.append(img);
  if (item.drive.error) thumb.append(chip("Drive error", "chip-danger chip-corner"));
  lazyPhoto(img, item.id);

  const body = document.createElement("div");
  body.className = "card-body";

  const top = document.createElement("div");
  top.className = "card-top";
  top.append(text("span", `#${item.id}`), text("span", formatDate(item.receivedAt)));

  body.append(top, text("div", title(item), "card-title"), statusChip(item));
  if (item.note) body.append(text("div", item.note, "card-note"));
  body.append(text("div", `From ${item.sender.name}`, "card-note"));

  el.append(thumb, body);
  return el;
}

function title(item) {
  const r = item.review;
  if (r.fish) return r.fish.name;
  if (r.status === "unidentifiable") return "Couldn't identify";
  if (r.status === "rejected") return "Rejected";
  if (item.kind === "sample" && item.appGuess) return item.appGuess.name;
  return "Unknown fish";
}

function statusChip(item) {
  const r = item.review;
  if (r.status === "identified") return chip("Identified", "");
  if (r.status === "confirmed") return chip("Sample confirmed", "");
  if (r.status === "unidentifiable") return chip("Couldn't identify", "chip-warn");
  if (r.status === "rejected") return chip("Rejected", "chip-danger");
  if (item.appGuess) {
    const sure = item.appGuess.confidence != null ? ` · ${Math.round(item.appGuess.confidence * 100)}%` : "";
    return chip(`App's guess: ${item.appGuess.name}${sure}`, "chip-plain");
  }
  return chip("No match from the app", "chip-plain");
}

// ---------- Photos (need the Authorization header, so they're fetched as blobs) ----------

const photoObserver = "IntersectionObserver" in window
  ? new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (!entry.isIntersecting) continue;
        photoObserver.unobserve(entry.target);
        showPhoto(entry.target, Number(entry.target.dataset.id));
      }
    }, { rootMargin: "300px" })
  : null;

function lazyPhoto(img, id) {
  img.dataset.id = id;
  if (photoObserver) photoObserver.observe(img); else showPhoto(img, id);
}

async function photoUrl(id) {
  if (!state.photoUrls.has(id)) {
    const blob = await (await api(`/api/admin/submissions/${id}/photo`)).blob();
    state.photoUrls.set(id, URL.createObjectURL(blob));
  }
  return state.photoUrls.get(id);
}

async function showPhoto(img, id) {
  try {
    img.src = await photoUrl(id);
    img.onload = () => img.classList.add("loaded");
  } catch { /* leave the placeholder */ }
}

// ---------- One photo ----------

async function openDetail(index) {
  if (index < 0 || index >= state.items.length) return;
  state.current = index;
  const item = state.items[index];
  const dialog = $("detail");

  $("detail-kind").textContent = item.kind === "sample" ? `Sample · #${item.id}` : `Needs identification · #${item.id}`;
  $("detail-title").textContent = title(item);

  const img = $("detail-img");
  img.removeAttribute("src");
  $("detail-full").removeAttribute("href");
  photoUrl(item.id).then((url) => {
    if (state.items[state.current]?.id !== item.id) return;
    img.src = url;
    $("detail-full").href = url;
  }).catch(() => {});

  renderFacts(item);
  renderReview(item);
  if (!dialog.open) dialog.showModal();
  document.querySelector(".detail-side").scrollTop = 0;
  $("review-error").hidden = true;
}

function renderFacts(item) {
  const facts = $("detail-facts");
  facts.replaceChildren();
  const add = (label, value) => {
    if (value == null || value === "") return;
    facts.append(text("dt", label));
    const dd = document.createElement("dd");
    if (value instanceof Node) dd.append(value); else dd.textContent = value;
    facts.append(dd);
  };

  add("Sent by", `${item.sender.name} · ${item.sender.email}`);
  add("Received", formatDate(item.receivedAt, true));
  add("Taken", item.takenAt ? formatDate(item.takenAt, true) : null);
  if (item.appGuess) {
    const sure = item.appGuess.confidence != null ? ` (${Math.round(item.appGuess.confidence * 100)}% sure)` : "";
    add("App's guess", item.appGuess.name + sure);
  } else {
    add("App's guess", "No confident match");
  }
  add("Note", item.note);
  if (item.location) {
    const { latitude, longitude } = item.location;
    const link = document.createElement("a");
    link.href = `https://www.openstreetmap.org/?mlat=${latitude}&mlon=${longitude}#map=12/${latitude}/${longitude}`;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    link.textContent = `${latitude}, ${longitude} (map)`;
    add("Location", link);
  }

  const drive = { done: "In Drive", moving: "Moving in Drive…", waiting: "Waiting to be copied to Drive" }[item.drive.state];
  if (item.drive.link) {
    const link = document.createElement("a");
    link.href = item.drive.link;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    link.textContent = `${drive}: ${item.drive.folder}`;
    add("Drive", link);
  } else {
    add("Drive", `${drive}: ${item.drive.folder}`);
  }
  if (item.drive.error) add("Drive error", item.drive.error);
}

function renderReview(item) {
  const r = item.review;
  const pending = r.status === "pending";

  const current = $("current-review");
  current.hidden = pending;
  current.classList.toggle("rejected", r.status === "rejected");
  if (!pending) {
    const what = {
      identified: `Identified as ${r.fish?.name}`,
      confirmed: `Sample confirmed: ${r.fish?.name}`,
      unidentifiable: "Couldn't be identified",
      rejected: "Rejected",
    }[r.status];
    const who = r.reviewedBy ? ` by ${r.reviewedBy}, ${formatDate(r.reviewedAt, true)}` : "";
    current.textContent = `${what}${who}.` + (r.note ? ` Note: ${r.note}` : "");
  }

  // A pending sample can be confirmed in one click; anything else uses the species box.
  const canConfirm = item.kind === "sample" && item.appGuess && (pending || r.status !== "confirmed");
  $("confirm-row").hidden = !canConfirm;
  if (canConfirm) $("confirm-btn").textContent = `Confirm: it's ${item.appGuess.name}`;

  const species = r.fish ?? (item.kind === "sample" && item.appGuess
    ? state.species.find((s) => s.id === item.appGuess.fishId) : null);
  $("species").value = species ? speciesLabel(species) : "";
  // With a one-click confirm above, saving a different species is the secondary choice.
  const identify = $("identify-btn");
  identify.textContent = canConfirm ? "Use this species instead" : pending ? "Save species" : "Change species";
  identify.className = `btn btn-block ${canConfirm ? "btn-secondary" : "btn-primary"}`;
  $("review-note").value = r.note ?? "";
  $("pending-btn").hidden = pending;
  $("unidentifiable-btn").hidden = r.status === "unidentifiable";
  $("reject-btn").hidden = r.status === "rejected";
}

async function review(status, fishId) {
  const item = state.items[state.current];
  if (!item) return;
  const error = $("review-error");
  error.hidden = true;

  const buttons = document.querySelectorAll("#review-form button");
  buttons.forEach((b) => { b.disabled = true; });
  try {
    const updated = await (await api(`/api/admin/submissions/${item.id}/review`, {
      method: "POST",
      body: JSON.stringify({ status, fishId, note: $("review-note").value }),
    })).json();

    toast(reviewMessage(updated));
    // Reviewed photos leave the waiting lists; elsewhere they're updated in place.
    const stays = (state.view === "identify" || state.view === "samples") ? updated.review.status === "pending"
      : state.view === "rejected" ? updated.review.status === "rejected"
      : ["identified", "confirmed", "unidentifiable"].includes(updated.review.status);

    if (stays) {
      state.items[state.current] = updated;
      renderGrid();
      openDetail(state.current);
    } else {
      state.items.splice(state.current, 1);
      state.total--;
      renderGrid();
      if (state.items.length === 0 && state.total > 0) await loadView(state.view);
      if (state.current < state.items.length) openDetail(state.current); // next photo
      else $("detail").close();
    }
    loadSummary();
  } catch (e) {
    if (e.message !== "Signed out") showError(error, e.message);
  } finally {
    buttons.forEach((b) => { b.disabled = false; });
  }
}

function reviewMessage(item) {
  const r = item.review;
  return {
    identified: `#${item.id} identified as ${r.fish?.name}.`,
    confirmed: `#${item.id} confirmed as ${r.fish?.name}.`,
    unidentifiable: `#${item.id} marked as couldn't identify.`,
    rejected: `#${item.id} rejected.`,
    pending: `#${item.id} moved back to waiting.`,
  }[r.status];
}

function saveSpecies() {
  const label = $("species").value.trim();
  const species = state.speciesByLabel.get(label)
    ?? state.species.find((s) => s.name.toLowerCase() === label.toLowerCase());
  if (!species) return showError($("review-error"), "Choose a species from the list.");

  const item = state.items[state.current];
  const isOwnGuess = item.kind === "sample" && item.appGuess?.fishId === species.id;
  review(isOwnGuess ? "confirmed" : "identified", species.id);
}

// ---------- Sections ----------

function showSection(section) {
  state.section = section;
  document.querySelectorAll(".topnav button").forEach((b) => {
    if (b.dataset.section === section) b.setAttribute("aria-current", "page"); else b.removeAttribute("aria-current");
  });
  $("photos-section").hidden = section !== "photos";
  $("users-section").hidden = section !== "users";
  $("export-section").hidden = section !== "export";
  if (section === "users") loadUsers();
  else if (section === "export") loadExportSummary();
  else { loadSummary(); loadView(state.view); }
}

// ---------- Training export ----------

// The chosen date is local midnight; the server compares in UTC.
function exportQuery() {
  const value = $("export-since").value;
  return value ? `?since=${encodeURIComponent(new Date(`${value}T00:00:00`).toISOString())}` : "";
}

async function loadExportSummary() {
  $("export-clear").hidden = !$("export-since").value;
  try {
    const summary = await (await api(`/api/admin/export/summary${exportQuery()}`)).json();
    $("export-total").textContent = summary.total === 0
      ? "No checked photos yet" + ($("export-since").value ? " in this period." : ". Identify or confirm photos under Photos first.")
      : `${summary.total} photo(s): ${summary.train} for training, ${summary.val} for validation.`;
    $("export-download").disabled = summary.total === 0;

    const rows = summary.species.map((s) => {
      const row = document.createElement("tr");
      const total = s.train + s.val;
      row.append(text("td", s.name, "name"), text("td", String(s.train), "num"),
        text("td", String(s.val), "num"), text("td", String(total), total ? "num" : "num zero"));
      return row;
    });
    $("export-body").replaceChildren(...rows);
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  }
}

async function downloadExport() {
  const button = $("export-download");
  button.disabled = true;
  button.textContent = "Preparing…";
  try {
    const response = await api(`/api/admin/export${exportQuery()}`);
    const blob = await response.blob();
    const name = /filename="?([^";]+)"?/.exec(response.headers.get("Content-Disposition") || "")?.[1] || "finsnap-training.zip";
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
    const missing = Number(response.headers.get("X-Export-Missing") || 0);
    toast(`Downloaded ${response.headers.get("X-Export-Photos")} photo(s)` +
      (missing ? `; ${missing} missing on the server were skipped.` : "."), missing > 0);
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  } finally {
    button.textContent = "Download ZIP";
    button.disabled = false;
  }
}

// ---------- Users ----------

async function loadUsers() {
  try {
    state.users = await (await api("/api/admin/users")).json();
    renderUsers();
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  }
}

function renderUsers() {
  const body = $("users-body");
  if (state.users.length === 0) {
    const row = document.createElement("tr");
    row.className = "empty-row";
    const cell = text("td", "No accounts yet. Use Add user to create one.");
    cell.colSpan = 7;
    row.append(cell);
    body.replaceChildren(row);
    return;
  }
  body.replaceChildren(...state.users.map(userRow));
}

function userRow(user) {
  const row = document.createElement("tr");
  if (!user.isActive) row.className = "disabled";

  const name = text("td", user.name, "name");
  if (user.isYou) name.append(" ", chip("You", "chip-plain"));
  const role = document.createElement("td");
  role.className = "chip-cell";
  role.append(user.isAdmin ? chip("Admin", "") : chip("User", "chip-plain"));
  const status = document.createElement("td");
  status.className = "chip-cell";
  status.append(user.isActive ? chip("Active", "") : chip("Disabled", "chip-danger"));

  const actions = document.createElement("td");
  const group = document.createElement("div");
  group.className = "row-actions";
  group.append(actionButton("Set password", "btn-secondary", () => openUserDialog("password", user)));
  if (!user.isYou) {
    group.append(actionButton(user.isAdmin ? "Remove admin" : "Make admin", "btn-secondary",
      () => updateUser(user, { isAdmin: !user.isAdmin })));
    group.append(user.isActive
      ? actionButton("Disable", "btn-danger-outline", () => updateUser(user, { isActive: false }))
      : actionButton("Enable", "btn-secondary", () => updateUser(user, { isActive: true })));
  }
  actions.append(group);

  actions.className = "actions-cell";
  row.append(name, text("td", user.email, "email"), role, status, text("td", String(user.photos), "num photos"),
    text("td", user.lastLoginAt ? formatDate(user.lastLoginAt, true) : "Never", "last"), actions);
  return row;
}

function actionButton(label, kind, onClick) {
  const button = text("button", label, `btn btn-small ${kind}`);
  button.type = "button";
  button.addEventListener("click", async () => {
    button.disabled = true;
    try { await onClick(); } finally { button.disabled = false; }
  });
  return button;
}

async function updateUser(user, change) {
  if (change.isActive === false &&
      !confirm(`Disable ${user.name}'s account? They are signed out at once and can't sign in until you enable it again.`)) return;
  if (change.isAdmin === false && !confirm(`Remove admin rights from ${user.name}? They won't be able to use this page.`)) return;
  try {
    const updated = await (await api(`/api/admin/users/${user.id}`, { method: "PATCH", body: JSON.stringify(change) })).json();
    state.users = state.users.map((u) => (u.id === updated.id ? updated : u));
    renderUsers();
    toast(change.isActive === false ? `${updated.name} is disabled and signed out.`
      : change.isActive ? `${updated.name} can sign in again.`
      : change.isAdmin ? `${updated.name} is now an admin.` : `${updated.name} is no longer an admin.`);
  } catch (e) {
    if (e.message !== "Signed out") toast(e.message, true);
  }
}

function openUserDialog(mode, user) {
  state.userDialog = { mode, user };
  const adding = mode === "add";
  $("user-dialog-title").textContent = adding ? "Add user" : `New password for ${user.name}`;
  $("user-dialog-intro").textContent = adding
    ? "They sign in to the FinSnap app with this email and password. Admins can also sign in here."
    : `${user.email} will be signed out everywhere and must use the new password.`;
  $("user-fields").hidden = !adding;
  $("user-admin-row").hidden = !adding;
  $("user-save").textContent = adding ? "Create account" : "Save password";
  $("user-name-input").value = "";
  $("user-email").value = "";
  $("user-password").value = "";
  $("user-password").type = "password";
  $("user-password-show").textContent = "Show";
  $("user-admin").checked = false;
  $("user-error").hidden = true;
  $("user-dialog").showModal();
  (adding ? $("user-name-input") : $("user-password")).focus();
}

async function saveUser(event) {
  event.preventDefault();
  const { mode, user } = state.userDialog;
  const error = $("user-error");
  error.hidden = true;
  const password = $("user-password").value;

  let path, body;
  if (mode === "add") {
    const name = $("user-name-input").value.trim();
    const email = $("user-email").value.trim();
    if (!name) return showError(error, "Enter the person's name.");
    if (!email) return showError(error, "Enter their email address.");
    if (password.length < 8) return showError(error, "The password must be at least 8 characters.");
    path = "/api/admin/users";
    body = { name, email, password, isAdmin: $("user-admin").checked };
  } else {
    if (password.length < 8) return showError(error, "The password must be at least 8 characters.");
    path = `/api/admin/users/${user.id}/password`;
    body = { password };
  }

  const save = $("user-save");
  save.disabled = true;
  try {
    const response = await api(path, { method: "POST", body: JSON.stringify(body) });
    $("user-dialog").close();
    if (mode === "add") {
      const created = await response.json();
      toast(`Account created for ${created.name}.`);
      await loadUsers();
    } else {
      toast(`Password changed for ${user.name}.`);
    }
  } catch (e) {
    if (e.message !== "Signed out") showError(error, e.message);
  } finally {
    save.disabled = false;
  }
}

function togglePasswordVisible() {
  const input = $("user-password");
  const show = input.type === "password";
  input.type = show ? "text" : "password";
  $("user-password-show").textContent = show ? "Hide" : "Show";
}

// 12 characters without look-alikes (0/O, 1/l/I), easy to read out or type on a phone.
function generatePassword() {
  const alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  const bytes = crypto.getRandomValues(new Uint32Array(12));
  const input = $("user-password");
  input.value = Array.from(bytes, (b) => alphabet[b % alphabet.length]).join("");
  input.type = "text";
  $("user-password-show").textContent = "Hide";
  input.select();
}

// ---------- Helpers ----------

function text(tag, value, className) {
  const el = document.createElement(tag);
  el.textContent = value;
  if (className) el.className = className;
  return el;
}

function chip(label, extra) {
  return text("span", label, `chip ${extra}`.trim());
}

function formatDate(iso, withTime = false) {
  // The API sends UTC without a zone marker; show it in the admin's local time.
  const date = new Date(/[zZ]|[+-]\d\d:?\d\d$/.test(iso) ? iso : `${iso}Z`);
  return date.toLocaleString(undefined, withTime
    ? { dateStyle: "medium", timeStyle: "short" }
    : { day: "numeric", month: "short", year: "numeric" });
}

function showError(el, message) {
  el.textContent = message;
  el.hidden = false;
}

let toastTimer;
function toast(message, isError = false) {
  const el = $("toast");
  el.textContent = message;
  el.classList.toggle("error", isError);
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.hidden = true; }, 3500);
}

// ---------- Wiring ----------

document.addEventListener("DOMContentLoaded", () => {
  $("signin-form").addEventListener("submit", signIn);
  $("signout").addEventListener("click", signOut);
  document.querySelectorAll(".tabs button").forEach((tab) => {
    tab.addEventListener("click", () => loadView(tab.dataset.view));
  });
  $("load-more").addEventListener("click", () => loadView(state.view, true));

  $("detail-close").addEventListener("click", () => $("detail").close());
  $("detail").addEventListener("click", (e) => { if (e.target === $("detail")) $("detail").close(); });
  $("detail").addEventListener("keydown", (e) => {
    if (e.target.matches("input, textarea")) return;
    if (e.key === "ArrowRight") { e.preventDefault(); openDetail(state.current + 1); }
    if (e.key === "ArrowLeft") { e.preventDefault(); openDetail(state.current - 1); }
  });

  $("confirm-btn").addEventListener("click", () => review("confirmed", state.items[state.current].appGuess.fishId));
  $("identify-btn").addEventListener("click", saveSpecies);
  $("species").addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); saveSpecies(); } });
  $("unidentifiable-btn").addEventListener("click", () => review("unidentifiable"));
  $("reject-btn").addEventListener("click", () => review("rejected"));
  $("pending-btn").addEventListener("click", () => review("pending"));

  document.querySelectorAll(".topnav button").forEach((b) => {
    b.addEventListener("click", () => { if (b.dataset.section !== state.section) showSection(b.dataset.section); });
  });
  $("add-user").addEventListener("click", () => openUserDialog("add"));
  $("export-since").addEventListener("change", loadExportSummary);
  $("export-clear").addEventListener("click", () => { $("export-since").value = ""; loadExportSummary(); });
  $("export-download").addEventListener("click", downloadExport);
  $("user-form").addEventListener("submit", saveUser);
  $("user-dialog-close").addEventListener("click", () => $("user-dialog").close());
  $("user-cancel").addEventListener("click", () => $("user-dialog").close());
  $("user-password-show").addEventListener("click", togglePasswordVisible);
  $("user-password-generate").addEventListener("click", generatePassword);
  $("user-dialog").addEventListener("close", () => { $("user-password").value = ""; });

  if (state.session) start(); else signedOut();
});
