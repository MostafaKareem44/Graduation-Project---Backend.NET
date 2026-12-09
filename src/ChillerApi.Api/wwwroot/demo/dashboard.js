const login = document.querySelector("#login");
const dashboard = document.querySelector("#dashboard");
const scope = document.querySelector("#scope");
const feedback = document.querySelector("#feedback");
const logout = document.querySelector("#logout");
let accessToken;

async function api(path, init = {}) {
    const headers = new Headers(init.headers);
    if (accessToken) headers.set("Authorization", "Bearer " + accessToken);
    const response = await fetch(path, { ...init, headers });
    if (!response.ok) {
        const error = await response.json().catch(() => ({}));
        if (response.status === 401 && accessToken) signedOut();
        throw new Error(error.detail || error.title || ("HTTP " + response.status));
    }
    return response.status === 204 ? undefined : response.json();
}

function signedOut() {
    accessToken = undefined;
    login.hidden = false;
    dashboard.hidden = true;
    logout.hidden = true;
}

function table(id, items, columns) {
    const tbody = document.getElementById(id);
    tbody.replaceChildren();
    for (const item of items) {
        const row = tbody.insertRow();
        for (const field of columns) row.insertCell().textContent = item[field] ?? "—";
    }
    if (!items.length) {
        const cell = tbody.insertRow().insertCell();
        cell.colSpan = columns.length;
        cell.textContent = "No records in this view.";
    }
}

function selectedScope() {
    const query = new URLSearchParams({ source: scope.elements.source.value });
    if (scope.elements.source.value !== "Live") query.set("runId", scope.elements.runId.value.trim());
    return query;
}

function utc(value) {
    return new Date(value).toISOString().replace("T", " ").slice(0, 19);
}

login.addEventListener("submit", async event => {
    event.preventDefault();
    feedback.textContent = "";
    const values = Object.fromEntries(new FormData(login));
    try {
        const result = await api("/api/v1/auth/login", {
            method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(values)
        });
        accessToken = result.accessToken;
        login.reset();
        login.hidden = true;
        dashboard.hidden = false;
        logout.hidden = false;
        const run = new URLSearchParams(location.search).get("runId");
        if (run) scope.elements.runId.value = run;
        if (scope.checkValidity()) scope.requestSubmit();
    } catch (error) { feedback.textContent = error.message; }
});

scope.elements.source.addEventListener("change", () => {
    const live = scope.elements.source.value === "Live";
    scope.elements.runId.disabled = live;
    scope.elements.runId.required = !live;
});

scope.addEventListener("submit", async event => {
    event.preventDefault();
    feedback.textContent = "Loading…";
    const query = selectedScope();
    try {
        const [summary, alerts, predictions, orders] = await Promise.all([
            api("/api/v1/dashboard/summary?" + query),
            api("/api/v1/alerts?" + query + "&take=10"),
            api("/api/v1/predictions?" + query + "&take=10"),
            api("/api/v1/work-orders?" + query + "&take=10")
        ]);
        document.querySelector("#devices").textContent = summary.latest.length;
        document.querySelector("#active").textContent = summary.openAlerts;
        document.querySelector("#queue").textContent = summary.queueDepth;
        table("readings", summary.latest.map(item => ({ ...item, observedAt: utc(item.observedAt),
            lastReceivedAt: utc(item.lastReceivedAt) })), ["deviceId", "observedAt", "lastReceivedAt"]);
        table("alerts", alerts, ["deviceId", "faultCode", "state"]);
        table("predictions", predictions, ["deviceId", "modelVersionId", "status", "score"]);
        table("orders", orders, ["id", "deviceId", "summary", "state"]);
        feedback.textContent = "";
    } catch (error) { feedback.textContent = error.message; }
});

logout.addEventListener("click", async () => {
    try { await api("/api/v1/auth/logout", { method: "POST" }); }
    finally { signedOut(); feedback.textContent = ""; }
});
