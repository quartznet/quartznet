// The form of the page "Try a schedule". Quartz.NET itself computes the result, in worker.js.
const $ = id => document.getElementById(id);
const form = $("try"), expression = $("try-expression"), format = $("try-format"), zone = $("try-zone");
const status = $("try-status"), error = $("try-error"), result = $("try-result");
const longestAnswer = 10_000;

let worker, ready = false, id = 0, answerTimer, typingTimer;

function startWorker(onReady) {
  ready = false;
  worker = new Worker(new URL("./worker.js", import.meta.url), { type: "module" });
  worker.onmessage = ({ data }) => {
    if (data.ready) {
      ready = true;
      onReady?.();
    } else if (data.failed) {
      fail(data.failed);
    } else if (data.id === id) {
      clearTimeout(answerTimer);
      show(data.preview);
    }
  };
  worker.onerror = event => { event.preventDefault(); fail(event.message); };
}

function fail(reason) {
  clearTimeout(answerTimer);
  result.hidden = true;
  status.textContent = `Quartz.NET could not run in this browser${reason ? `: ${reason}` : ""}. Reload the page to try again.`;
}

function ask() {
  history.replaceState(null, "", address());
  if (!ready) {
    return;
  }

  clearTimeout(answerTimer);
  answerTimer = setTimeout(() => {
    worker.terminate();
    // The new worker waits for another expression: this one would only stop it again.
    startWorker();
    showError("expression", "This expression takes too long to compute here.");
  }, longestAnswer);
  worker.postMessage({ id: ++id, expression: expression.value.trim(), unix: format.value === "unix", timeZone: zone.value.trim() });
}

function address() {
  const url = new URL(location.href);
  url.search = new URLSearchParams({ cron: expression.value.trim(), ...(format.value === "unix" && { format: "unix" }), tz: zone.value.trim() });
  return url;
}

function showError(field, message) {
  status.textContent = "";
  error.textContent = message ?? "";
  expression.setAttribute("aria-invalid", field === "expression");
  zone.setAttribute("aria-invalid", field === "timeZone");
  result.hidden = Boolean(message);
}

function show(preview) {
  showError(preview.errorField, preview.error);
  if (preview.error) {
    return;
  }

  const stored = format.value === "unix" ? ` Quartz.NET stores it as ${preview.expression}.` : "";
  $("try-meaning").textContent = `${preview.description}.${stored}`;
  $("try-warning").hidden = !preview.everySecond;
  $("try-runs").replaceChildren(...preview.runs.map(run => item(run, true)));
  if (preview.runs.length === 0) {
    $("try-runs").textContent = "It has no more runs.";
  }

  const change = preview.clockChange;
  $("try-change").hidden = !change;
  if (change) {
    const minutes = Math.abs(change.minutes);
    const amount = minutes % 60 === 0 ? `${minutes / 60} hour${minutes === 60 ? "" : "s"}` : `${minutes} minutes`;
    $("try-change-text").textContent = `The clocks go ${change.minutes > 0 ? "forward" : "back"} ${amount} on ${date(change.at)}. The runs around it:`;
    $("try-change-runs").replaceChildren(...change.runs.map(run => item(run, false)));
  }

  $("try-fluent").textContent = preview.fluent;
  $("try-attribute").textContent = preview.attribute;
}

// The times are those of the schedule's zone, so they are shown as they are written and never converted.
const wallClock = run => new Date(`${run.slice(0, 19)}Z`);
const dateFormat = new Intl.DateTimeFormat("en-GB", { weekday: "short", day: "numeric", month: "short", year: "numeric", timeZone: "UTC" });
const date = run => dateFormat.format(wallClock(run));

function item(run, relative) {
  const li = document.createElement("li"), time = document.createElement("time"), small = document.createElement("small");
  const seconds = run.slice(17, 19);
  time.dateTime = run;
  time.textContent = `${date(run)}, ${run.slice(11, 16)}${seconds === "00" ? "" : `:${seconds}`}`;
  small.textContent = `UTC${run.slice(19)}${relative ? `, ${until(run)}` : ""}`;
  li.append(time, " ", small);
  return li;
}

const relativeFormat = new Intl.RelativeTimeFormat("en", { style: "short" });
function until(run) {
  const seconds = (new Date(run) - Date.now()) / 1000;
  const [unit, length] = [["day", 86400], ["hour", 3600], ["minute", 60], ["second", 1]].find(([, length]) => seconds >= length) ?? ["second", 1];
  return relativeFormat.format(Math.floor(seconds / length), unit);
}

async function copy(button, text) {
  const label = button.textContent;
  try {
    await navigator.clipboard.writeText(text);
    button.textContent = "Copied";
  } catch {
    button.textContent = "Could not copy";
  }
  setTimeout(() => button.textContent = label, 1500);
}

form.addEventListener("submit", event => { event.preventDefault(); ask(); });
form.addEventListener("input", () => { clearTimeout(typingTimer); typingTimer = setTimeout(ask, 250); });
form.addEventListener("click", ({ target }) => {
  if (target.dataset.cron) {
    expression.value = target.dataset.cron;
    format.value = "quartz";
    ask();
  } else if (target.dataset.copy) {
    copy(target, $(target.dataset.copy).textContent);
  } else if (target.id === "try-share") {
    copy(target, address().href);
  }
});

const query = new URLSearchParams(location.search);
expression.value = query.get("cron") ?? "0 0 7 ? * MON-FRI";
format.value = query.get("format") === "unix" ? "unix" : "quartz";
zone.value = query.get("tz") || Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
$("try-zones").append(...["UTC", ...Intl.supportedValuesOf?.("timeZone") ?? []].map(name => new Option(name, name)));
form.hidden = false;
startWorker(ask);
