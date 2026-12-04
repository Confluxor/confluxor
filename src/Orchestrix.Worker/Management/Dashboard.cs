namespace Orchestrix.Worker.Management;

internal static class Dashboard
{
    internal const string Html = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Orchestrix Operations</title>
        <link rel="stylesheet" href="/dashboard.css">
        <script defer src="/dashboard.js"></script>
        <main>
          <h1>Orchestrix Operations</h1>
          <p id="health" role="status">Checking readiness…</p>
          <section aria-labelledby="tasks">
            <h2 id="tasks">Queue check</h2>
            <p>Submit a local queue check or look up a previous check by task ID.</p>
            <label for="token">Management token</label>
            <input id="token" type="password" maxlength="64" autocomplete="off" spellcheck="false">
            <label for="id">Task ID</label>
            <input id="id" maxlength="36" autocomplete="off" spellcheck="false">
            <div class="actions">
              <button id="submit" type="button">Submit check</button>
              <button id="status" type="button">Check status</button>
            </div>
            <p id="result" role="status"></p>
          </section>
        </main>
        </html>
        """;

    internal static string WithTelemetry => Html.Replace(
        "<p id=\"result\" role=\"status\"></p>",
        """<p id="result" role="status"></p><button id="telemetry" type="button">View task telemetry</button><p id="trace" role="status"></p>""",
        StringComparison.Ordinal);

    internal const string Style = """
        :root { color-scheme: light dark; font-family: system-ui, sans-serif; }
        body { margin: 0; background: Canvas; color: CanvasText; }
        main { max-width: 42rem; margin: 4rem auto; padding: 0 1.25rem; }
        section { border: 1px solid GrayText; border-radius: .75rem; padding: 1.25rem; }
        h2 { margin-top: 0; }
        label { display: block; margin-top: 1rem; }
        input { box-sizing: border-box; width: 100%; margin-top: .25rem; }
        input, button { padding: .65rem; font: inherit; }
        .actions { display: flex; flex-wrap: wrap; gap: .5rem; margin-top: 1rem; }
        #result { overflow-wrap: anywhere; min-height: 1.5em; }
        """;

    internal const string Script = """
        const element = id => document.getElementById(id);
        const tokenField = element("token");
        const idField = element("id");
        const result = element("result");
        const buttons = [element("submit"), element("status")];

        async function request(url, options = {}) {
          return fetch(url, { ...options, cache: "no-store", redirect: "error",
            credentials: "omit", signal: AbortSignal.timeout(3000) });
        }

        async function refreshHealth() {
          try {
            const response = await request("/health/ready");
            element("health").textContent = response.ok ? "Service ready" : "Service unavailable";
          } catch {
            element("health").textContent = "Service unreachable";
          }
        }

        async function operate(submit) {
          const token = tokenField.value.trim();
          if (!/^[0-9a-f]{64}$/i.test(token)) {
            result.textContent = "Enter a valid management token.";
            return;
          }
          const previous = idField.value.trim();
          const id = submit && !previous ? crypto.randomUUID() : previous;
          if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id)) {
            result.textContent = "Enter a task ID.";
            return;
          }
          idField.value = id;
          for (const button of buttons) button.disabled = true;
          tokenField.disabled = idField.disabled = true;
          const url = "/api/v1/tasks/" + id;
          const headers = { Authorization: "Bearer " + token };
          result.textContent = "Contacting service…";
          try {
            for (let attempt = 0; attempt < 8; attempt++) {
              const response = await request(url, { method: attempt === 0 && submit ? "PUT" : "GET", headers });
              if (!response.ok) {
                const messages = { 401: "Credential rejected.", 403: "Submission permission required.",
                  404: "Task not found.", 429: "Queue capacity reached.", 503: "Service unavailable." };
                result.textContent = messages[response.status] ?? "Request rejected.";
                return;
              }
              const task = await response.json();
              result.textContent = task.state === "completed" ? "Queue check completed." : "Queue check queued.";
              if (task.state === "completed" || !submit) return;
              if (attempt < 7) await new Promise(resolve => setTimeout(resolve, 1500));
            }
            result.textContent = "Queue check pending. Use Check status to refresh.";
          } catch {
            result.textContent = "Request outcome unavailable. Keep the task ID and check status.";
          } finally {
            for (const button of buttons) button.disabled = false;
            tokenField.disabled = idField.disabled = false;
            void refreshHealth();
          }
        }

        buttons[0].addEventListener("click", () => void operate(true));
        buttons[1].addEventListener("click", () => void operate(false));
        element("telemetry")?.addEventListener("click", async () => {
          const trace = element("trace");
          const token = tokenField.value.trim();
          const id = idField.value.trim();
          if (!/^[0-9a-f]{64}$/i.test(token) || !/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id)) {
            trace.textContent = "Enter a valid management token and task ID.";
            return;
          }
          const button = element("telemetry");
          button.disabled = true;
          try {
            const response = await request("/api/v1/tasks/" + id + "/telemetry",
              { headers: { Authorization: "Bearer " + token } });
            if (!response.ok) {
              trace.textContent = "Task telemetry unavailable.";
              return;
            }
            const view = await response.json();
            const events = view.telemetry.events;
            const lines = events.map(event => (event.signal === 0 ? "Observed queued" : "Observed completed")
              + " at " + event.occurredAt);
            trace.textContent = view.task.id + " · " + view.task.state + ". "
              + (lines.length ? lines.join(" · ") : "No retained observations.");
          } catch {
            trace.textContent = "Task telemetry unavailable.";
          } finally {
            button.disabled = false;
          }
        });
        void refreshHealth();
        """;
}
