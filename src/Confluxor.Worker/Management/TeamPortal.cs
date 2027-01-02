using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Management;

/// <summary>Public registration only; access tokens are held only by the browser tab.</summary>
public sealed record TeamPortalRegistration(string Issuer, string Discovery, string AuthorizationEndpoint,
    string TokenEndpoint, string ClientId, string RedirectUri, string ResourceParameter, string Resource, string Scope)
{
    public IReadOnlyDictionary<string, string>? ScopeMappings { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(TeamPortalRegistration))]
internal partial class TeamPortalJson : JsonSerializerContext;

public static class TeamPortal
{
    public static TeamPortalRegistration LoadRegistration(string path)
    {
        if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 16384)
            throw new InvalidOperationException("Invalid public portal registration.");
        var value = JsonSerializer.Deserialize(File.ReadAllBytes(path), TeamPortalJson.Default.TeamPortalRegistration)
            ?? throw new InvalidOperationException("Missing public portal registration.");
        if (value.ScopeMappings is not null)
            throw new InvalidOperationException("Scope mappings belong to the identity issuer, not the portal registration.");
        Validate(value);
        return value;
    }

    public static void Validate(TeamPortalRegistration value) => Validate(value, "/team/callback");

    private static void Validate(TeamPortalRegistration value, string callbackPath)
    {
        var urls = new[] { value.Issuer, value.Discovery, value.AuthorizationEndpoint, value.TokenEndpoint, value.RedirectUri };
        if (urls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) ||
            new Uri(value.Issuer).GetLeftPart(UriPartial.Authority) != new Uri(value.Discovery).GetLeftPart(UriPartial.Authority) ||
            new Uri(value.RedirectUri).AbsolutePath != callbackPath ||
            value.ResourceParameter is not ("resource" or "audience") ||
            new[] { value.ClientId, value.Resource, value.Scope }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 2048 || s.Any(char.IsControl)))
            throw new InvalidOperationException("Invalid public portal registration.");
    }

    public static string ContentSecurityPolicy(TeamPortalRegistration registration) => ContentSecurityPolicy(registration, "/team/callback");

    internal static string ContentSecurityPolicy(TeamPortalRegistration registration, string callbackPath, TeamPortalRegistration? owner = null)
    {
        Validate(registration, callbackPath);
        if (owner != null) Validate(owner, callbackPath);
        var registrations = owner == null ? new[] { registration } : new[] { registration, owner };
        var origins = string.Join(" ", registrations.SelectMany(item => new[] { item.Discovery, item.TokenEndpoint })
            .Select(url => new Uri(url).GetLeftPart(UriPartial.Authority)).Distinct(StringComparer.Ordinal));
        return "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self' " + origins +
            "; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    }

    public static void Map(WebApplication app, TeamPortalRegistration registration)
    {
        Validate(registration);
        var allowedOrigin = new Uri(registration.RedirectUri).GetLeftPart(UriPartial.Authority);
        app.MapGet("/team", (HttpContext context) => Page(context, Html));
        app.MapGet("/team/callback", (HttpContext context) => Page(context, CallbackHtml));
        app.MapGet("/team/app.js", () => Results.Content(Script, "text/javascript; charset=utf-8"));
        app.MapGet("/team/callback.js", () => Results.Content(CallbackScript, "text/javascript; charset=utf-8"));
        app.MapGet("/team/style.css", () => Results.Content(Style, "text/css; charset=utf-8"));
        app.MapGet("/team/registration", (HttpContext context) => Origin(context)
            ? Results.Json(registration, TeamPortalJson.Default.TeamPortalRegistration) : Results.BadRequest());
        bool Origin(HttpContext context) => context.Request.IsHttps &&
            context.Request.Scheme + "://" + context.Request.Host == allowedOrigin;
        IResult Page(HttpContext context, string html)
        {
            if (!Origin(context)) return Results.BadRequest();
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Content-Security-Policy"] = ContentSecurityPolicy(registration);
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Content(html, "text/html; charset=utf-8");
        }
    }

    public const string Html = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Confluxor workspace</title><link rel="stylesheet" href="/team/style.css"><script defer src="/team/app.js"></script>
        <main><h1>Confluxor workspace</h1><p>Review work, answer questions and control draft publication.</p>
        <section aria-labelledby="session-title"><h2 id="session-title">Session</h2><button id="login">Sign in</button> <button id="logout">Sign out</button>
        <label for="workspace">Workspace ID</label><input id="workspace" maxlength="36" autocomplete="off"><button id="select-workspace">Select workspace</button></section>
        <p id="status" role="status" aria-live="polite">Sign in to continue.</p>
        <div id="workspace-notice" role="status" aria-live="polite"></div>
        <section aria-labelledby="work-title"><h2 id="work-title">My work</h2><div class="actions"><button id="tasks">Assigned work</button><button id="runs">Run history</button><button id="questions">Outstanding questions</button><button id="balance">Remaining credit</button></div>
        <label for="task">Task ID</label><input id="task" maxlength="36"><label for="run">Run ID</label><input id="run" maxlength="36">
        <label for="mode">Mode</label><select id="mode"><option>Analyze</option><option>Assist</option><option>Build</option></select>
        <div class="actions"><button id="task-show">Task details</button><button id="run-start">Start run</button><button id="run-show">Run status</button><button id="run-graph">Stage graph</button><button id="run-investigate">Investigate run</button><button id="run-output">Analysis or assistance output</button><button id="history">Run events</button><button id="continue">Continue run</button><button id="review">Review candidate and publication manifest</button></div>
        <div id="question-fields"></div><button id="answer" disabled>Submit answers for this revision</button>
        <h3>Candidate approval</h3><p>Read the changes and exact manifest below before approving. Approval and publication are separate actions.</p>
        <label for="digest">Reviewed manifest digest</label><input id="digest" maxlength="64" readonly>
        <label for="approval"><input id="approval" type="checkbox">I reviewed this exact manifest and approve draft publication.</label>
        <button id="approve" disabled>Approve exact manifest</button> <button id="publish" disabled>Publish approved draft</button>
        <label for="recovery-digest">Previously claimed manifest digest</label><input id="recovery-digest" maxlength="64">
        <button id="draft-reconcile">Check for existing draft</button></section>
        <section aria-labelledby="usage-title"><h2 id="usage-title">Usage</h2><label for="from">From (UTC)</label><input id="from" type="date"><label for="to">Until, exclusive (UTC)</label><input id="to" type="date"><button id="usage">My usage</button></section>
        <section aria-labelledby="observability-title"><h2 id="observability-title">Workspace observability</h2>
        <label for="obs-view">Dashboard</label><select id="obs-view"><option value="execution">Execution</option><option value="financial">Workspace financial</option><option value="self-financial">My financial activity</option><option value="quality">Engineering quality</option><option value="providers">Provider comparisons</option><option value="incidents">Alerts and drift</option><option value="policies">Rules and baselines</option></select>
        <label for="obs-from">Start date (UTC)</label><input id="obs-from" type="date">
        <label for="obs-until">End date, exclusive (UTC)</label><input id="obs-until" type="date">
        <button id="obs-load">Load dashboard</button> <button id="obs-runs">Find my runs in this window</button><p id="obs-status" role="status" aria-live="polite"></p><div id="obs-results"></div>
        <a href="#outcomes-title">Reviewed outcomes and weekly adoption reports</a></section>
        <section aria-labelledby="outcomes-title"><h2 id="outcomes-title">My AI work and team adoption</h2>
        <p>Optional weekly reports describe reviewed outcomes and evidence coverage. They do not grant execution or publication permission.</p>
        <label for="report-week">Week starting Monday (UTC)</label><input id="report-week" type="date">
        <label for="report-scope">Report scope</label><select id="report-scope"><option value="self">My work</option><option value="aggregate">Workspace aggregate</option><option value="member">Authorised named review</option></select>
        <label for="report-member">Named member ID (requires a separate review grant)</label><input id="report-member" maxlength="36" autocomplete="off">
        <button id="report-load">View weekly report</button> <button id="self-cost">My cost per accepted task</button><p id="report-status" role="status" aria-live="polite">Reporting has not been requested.</p>
        <div id="report-results"></div>
        <details><summary>Confirm or correct a reviewed task outcome</summary><p>Outcome confirmation records review evidence. It does not approve publication or change execution permissions. After an uncertain response, reload the task history before another decision.</p>
        <label for="report-task">Outcome task ID</label><input id="report-task" maxlength="36" autocomplete="off"><button id="outcome-load">Inspect current task outcome</button>
        <div id="outcome-results"></div><label for="outcome-run">Reviewed run</label><select id="outcome-run"></select>
        <label for="outcome-disposition">Explicit outcome</label><select id="outcome-disposition"><option value="">Choose outcome</option><option>Accepted</option><option>Rejected</option><option>Cancelled</option></select>
        <label for="outcome-rework"><input id="outcome-rework" type="checkbox">Reviewed material rework (preserve when correcting unless correcting this fact)</label>
        <label for="outcome-supersedes">Prior operation ID being corrected (empty for first confirmation)</label><input id="outcome-supersedes" maxlength="36" autocomplete="off">
        <label for="outcome-confirmed"><input id="outcome-confirmed" type="checkbox">I explicitly confirm this reviewed outcome; this does not approve publication.</label>
        <button id="outcome-save" disabled>Record reviewed outcome</button><p id="outcome-status" role="status"></p></details></section>
        <details><summary>Workspace administration</summary><p>These operations require current server-granted administrator authority.</p>
        <div class="actions"><button id="members">Members</button><button id="sources">Integrations and verified mappings</button><button id="admin-backlog">Backlog by owner and status</button><button id="admin-usage">Workspace usage and reconciliation</button></div>
        <h3>Uncertain executions</h3>
        <div class="actions"><button id="recovery-load">Load unresolved executions</button><button id="recovery-next" disabled>Next page</button></div>
        <label for="recovery-case">Job and unresolved status</label><select id="recovery-case"></select>
        <button id="recovery-apply" disabled>Apply recorded execution receipt</button>
        <label for="member">Member ID</label><input id="member" maxlength="36"><button id="member-usage">Member usage</button><button id="member-balance">Load credit and version</button>
        <label for="credit-change">Credit change</label><select id="credit-change"><option value="0">Enrol pilot</option><option value="1">Top up</option><option value="2">Revoke</option><option value="3">Set ceiling</option></select>
        <label for="usd">USD (up to six decimal places)</label><input id="usd" inputmode="decimal"><label for="reason">Reason</label><input id="reason" maxlength="240"><button id="credit" disabled>Apply versioned credit change</button>
        <h3>Verified source mapping</h3><label for="connection">Connection ID</label><input id="connection" maxlength="36"><label for="container">Container</label><input id="container"><label for="account">Source account</label><input id="account"><label for="mapping-principal">Verified principal ID (empty removes mapping)</label><input id="mapping-principal" maxlength="36"><label for="mapping-version">Mapping version</label><input id="mapping-version" type="number" min="0"><button id="mapping-list">View mappings</button><button id="mapping">Update mapping</button></details>
        <section aria-labelledby="result-title"><h2 id="result-title">Results</h2><div id="results"></div></section></main></html>
        """;

    public const string CallbackHtml = """
        <!doctype html><html lang="en"><meta charset="utf-8"><title>Confluxor sign-in</title><script defer src="/team/callback.js"></script><p>Completing sign-in. Return to the workspace window.</p></html>
        """;
    public const string CallbackScript = """
        "use strict";
        const callback = new URL(location.href);
        history.replaceState(null, "", "/team/callback");
        if (window.opener && callback.searchParams.getAll("code").length === 1 && callback.searchParams.getAll("state").length === 1 && !callback.searchParams.has("error")) {
          window.opener.postMessage({kind:"confluxor-sign-in",code:callback.searchParams.get("code"),state:callback.searchParams.get("state")}, location.origin);
        }
        window.close();
        """;
    public const string Style = """
        :root{color-scheme:light dark;font-family:system-ui,sans-serif}body{margin:0;background:Canvas;color:CanvasText}main{max-width:64rem;margin:2rem auto;padding:0 1rem}section,details{border:1px solid GrayText;border-radius:.6rem;padding:1rem;margin:1rem 0}label{display:block;margin-top:.75rem}input,select,button,textarea{font:inherit;padding:.55rem;max-width:100%;box-sizing:border-box}input:not([type=checkbox]),textarea{width:100%}.actions{display:flex;flex-wrap:wrap;gap:.5rem;margin:.7rem 0}button{margin:.25rem 0}button:focus-visible,input:focus-visible,select:focus-visible,summary:focus-visible,textarea:focus-visible{outline:3px solid Highlight;outline-offset:3px}table{border-collapse:collapse;width:100%;display:block;overflow:auto}th,td{border:1px solid GrayText;padding:.5rem;text-align:left;vertical-align:top;white-space:pre-wrap;overflow-wrap:anywhere}pre{white-space:pre-wrap;overflow-wrap:anywhere}#status{min-height:1.5rem}meter{width:100%}
        """;

    public const string Script = """
        "use strict";
        const el=id=>document.getElementById(id), status=message=>{el("status").textContent=message;};
        let bearer=null, workspace=null, generation=0, reportGeneration=0, observationGeneration=0, outcomeGeneration=0, outcomeReview=null, question=null, review=null, approved=null, credit=null;
        const guid=value=>/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value);
        const id=name=>{const value=el(name).value.trim();if(!guid(value))throw new Error("Enter a valid "+name+" ID.");return value;};
        const text=value=>value===null?"Unknown":typeof value==="object"?JSON.stringify(value,null,2):String(value);
        let recoveryCases=[];
        function clearRecovery(){recoveryCases=[];el("recovery-case").replaceChildren();el("recovery-next").disabled=el("recovery-apply").disabled=true;}
        function clearScope(){el("workspace-notice").textContent="";clearRecovery();generation++;reportGeneration++;clearObservations();clearOutcome();workspace=null;question=review=approved=credit=null;el("results").replaceChildren();el("report-results").replaceChildren();el("report-status").textContent="Reporting has not been requested.";el("question-fields").replaceChildren();for(const name of ["task","run","digest","recovery-digest","member","connection","container","account","mapping-principal","mapping-version","reason","usd","report-member","report-task"])el(name).value="";el("approval").checked=false;for(const name of ["answer","approve","publish","credit"])el(name).disabled=true;}
        let sessionGeneration=0;
        function logout(){sessionGeneration++;bearer=null;clearScope();el("workspace").value="";status("Signed out. Session data cleared.");}
        const fieldLabel=key=>({id:"ID",task:"Task ID",run:"Run ID",workspace:"Workspace ID",requester:"Requester",distinctRequested:"Requested tasks",distinctProduced:"Produced tasks",distinctCompleted:"Completed tasks",availableUsd:"Available USD",reservedUsd:"Reserved USD",settledUsd:"Settled USD",providerSettledUsd:"Provider settled USD",unresolvedUsd:"Unresolved USD",hardCeilingUsd:"Hard ceiling USD",fromUtc:"From (UTC)",toUtc:"Until (UTC)",balanceAsOfUtc:"Balance as of (UTC)",digest:"Manifest digest",spendingEstimate:"Spending estimate (USD)",estimatedUsd:"Estimated spend (USD, complete coverage)",coveredEstimatedUsd:"Estimated spend for covered dispatches (USD)",pairedActualUsd:"Actual spend with matched estimates (USD)",actualMinusEstimatedUsd:"Actual minus estimated spend for matched settlements (USD)","repository-base":"Repository and base revision"}[key]??key.replace(/([a-z0-9])([A-Z])/g,"$1 $2").replace(/^./,first=>first.toUpperCase()));
        const modeLabel=value=>({0:"Analyze",1:"Build",2:"Assist"}[value]??String(value));
        function detail(value,title){const table=document.createElement("table"),caption=document.createElement("caption");caption.textContent=title;table.append(caption);for(const [key,item] of Object.entries(value)){const row=document.createElement("tr"),label=document.createElement("th"),cell=document.createElement("td");label.scope="row";label.textContent=fieldLabel(key);if(item&&typeof item==="object"&&!Array.isArray(item))cell.append(detail(item,fieldLabel(key)));else if(Array.isArray(item)||typeof item==="string"&&(item.includes("\n")||/^(diff|patch|code|before|after)$/.test(key))){const pre=document.createElement("pre");pre.textContent=text(item);cell.append(pre);}else cell.textContent=(key==="mode"||key==="firstMode")?modeLabel(item):text(item);row.append(label,cell);table.append(row);}return table;}
        function render(value,title="API result",append=false,target="results"){const root=el(target);if(!append)root.replaceChildren();const heading=document.createElement("h3");heading.textContent=title;root.append(heading);if(Array.isArray(value)){if(!value.length){const p=document.createElement("p");p.textContent="No records in this scope.";root.append(p);return;}const table=document.createElement("table"),caption=document.createElement("caption");caption.textContent=title;table.append(caption);const keys=[...new Set(value.flatMap(row=>Object.keys(row)))],head=document.createElement("tr");for(const key of keys){const th=document.createElement("th");th.scope="col";th.textContent=fieldLabel(key);head.append(th);}table.append(head);for(const row of value){const tr=document.createElement("tr");for(const key of keys){const td=document.createElement("td");td.textContent=(key==="mode"||key==="firstMode")?modeLabel(row[key]):text(row[key]??null);tr.append(td);}table.append(tr);}root.append(table);}else if(value&&typeof value==="object")root.append(detail(value,title));else{const pre=document.createElement("pre");pre.textContent=text(value);root.append(pre);}}

        async function fetchBounded(url,options={}){const response=await fetch(url,{...options,redirect:"error",credentials:"omit",cache:"no-store",signal:AbortSignal.timeout(15000)});const reader=response.body?.getReader();let bytes=0,chunks=[];if(reader){for(;;){const item=await reader.read();if(item.done)break;bytes+=item.value.byteLength;if(bytes>1048576){await reader.cancel();throw new Error("Response exceeds the client limit.");}chunks.push(item.value);}}const body=new Uint8Array(bytes);let offset=0;for(const chunk of chunks){body.set(chunk,offset);offset+=chunk.length;}return {response,body:new TextDecoder().decode(body)};}
        class DiscardedResponse extends Error {constructor(){super("Workspace changed; previous response discarded.");}}
        async function api(path,method="GET",body,affectsWorkflow=true,requestWorkspace=workspace){if(!bearer||!requestWorkspace)throw new Error("Sign in and select a workspace first.");const current=generation;const headers={Authorization:"Bearer "+bearer};if(body!==undefined)headers["Content-Type"]="application/json";const result=await fetchBounded(path,{method,headers,body:body===undefined?undefined:JSON.stringify(body)});if(current!==generation)throw new DiscardedResponse();if(result.response.status===401){logout();status("Session expired or permission denied. Sign in again.");throw new Error("Session expired or permission denied. Sign in again.");}if(!result.response.ok){if(affectsWorkflow){review=approved=null;el("digest").value="";el("approval").checked=false;el("approve").disabled=el("publish").disabled=true;}const messages={403:"Permission denied.",404:"No accessible record in this workspace.",409:"Stale revision or version conflict. Refresh and review again.",422:"The request was denied by server policy.",429:"Service capacity reached; retry later.",503:"Outcome unresolved. Refresh status; do not repeat publication blindly."};throw new Error(messages[result.response.status]??"Request rejected.");}if(affectsWorkflow)status(result.response.status===202?"Waiting. Refresh run status; no automatic answers or approval.":"Request completed.");return result.body?JSON.parse(result.body):null;}
        const base=()=>"/api/v1/workspaces/"+workspace;
        const runPath=()=>base()+"/backlog/"+id("task")+"/runs/"+id("run");
        const period=()=>{const from=el("from").value,to=el("to").value;if(!/^\d{4}-\d{2}-\d{2}$/.test(from)||!/^\d{4}-\d{2}-\d{2}$/.test(to)||to<=from)throw new Error("Choose an increasing UTC date range.");return "?fromUtc="+encodeURIComponent(from+"T00:00:00Z")+"&toUtc="+encodeURIComponent(to+"T00:00:00Z");};
        function on(name,action){el(name).addEventListener("click",async()=>{try{await action();}catch{status("Request unavailable or invalid input. Refresh the relevant view before retrying.");}});}
        const errorStatus=error=>status(error instanceof Error&&error.message&&!error.message.includes("http")?error.message:"Request unavailable; refresh status before retrying.");
        const pending=new Map();
        function safeOn(name,action){
          el(name).addEventListener("click",async()=>{
            const current=generation,session=sessionGeneration;
            if(pending.get(name)===current)return;
            pending.set(name,current);
            try{await action();}
            catch(error){
              if(current===generation)errorStatus(error);
              else if(session===sessionGeneration&&error instanceof DiscardedResponse)
                el("workspace-notice").textContent="Workspace changed; previous response discarded.";
            }
            finally{if(pending.get(name)===current)pending.delete(name);}
          });
        }
        const encode=value=>btoa(String.fromCharCode(...value)).replace(/=/g,"").replace(/\+/g,"-").replace(/\//g,"_");
        async function login(){logout();const popup=window.open("about:blank","confluxor-sign-in","popup,width=600,height=750");if(!popup)throw new Error("Allow the sign-in popup and try again.");const attempt=generation;let stop;try{const configResult=await fetchBounded("/team/registration");if(!configResult.response.ok)throw new Error();const config=JSON.parse(configResult.body);const metadataResult=await fetchBounded(config.discovery);if(!metadataResult.response.ok)throw new Error();const metadata=JSON.parse(metadataResult.body);if(metadata.issuer!==config.issuer||metadata.authorization_endpoint!==config.authorizationEndpoint||metadata.token_endpoint!==config.tokenEndpoint||!metadata.code_challenge_methods_supported?.includes("S256"))throw new Error();const state=encode(crypto.getRandomValues(new Uint8Array(32))),verifier=encode(crypto.getRandomValues(new Uint8Array(32))),challenge=encode(new Uint8Array(await crypto.subtle.digest("SHA-256",new TextEncoder().encode(verifier))));const url=new URL(config.authorizationEndpoint);url.search=new URLSearchParams({response_type:"code",client_id:config.clientId,redirect_uri:config.redirectUri,scope:config.scope,[config.resourceParameter]:config.resource,state,code_challenge_method:"S256",code_challenge:challenge});const callback=new Promise((resolve,reject)=>{const timer=setTimeout(()=>{stop();reject(new Error());},180000);const listener=event=>{if(event.origin!==location.origin||event.source!==popup||event.data?.kind!=="confluxor-sign-in"||event.data.state!==state||typeof event.data.code!=="string"||!event.data.code||event.data.code.length>4096)return;stop();resolve(event.data.code);};stop=()=>{clearTimeout(timer);window.removeEventListener("message",listener);};window.addEventListener("message",listener);});popup.location.href=url.href;const code=await callback;if(attempt!==generation)throw new Error();const tokens=await fetchBounded(config.tokenEndpoint,{method:"POST",headers:{"Content-Type":"application/x-www-form-urlencoded"},body:new URLSearchParams({grant_type:"authorization_code",client_id:config.clientId,redirect_uri:config.redirectUri,code,code_verifier:verifier})});if(!tokens.response.ok)throw new Error();const token=JSON.parse(tokens.body);if(attempt!==generation||String(token.token_type).toLowerCase()!=="bearer"||typeof token.access_token!=="string"||token.access_token.length<1||token.access_token.length>8185)throw new Error();bearer=token.access_token;status("Signed in. Select your workspace.");}catch{if(attempt!==generation)return;logout();throw new Error("Sign-in failed. Check the configured issuer and browser support.");}finally{stop?.();popup.close();}}
        on("login",login);on("logout",logout);
        el("select-workspace").addEventListener("click",async()=>{
          clearScope();
          const current=generation;
          try{
            const selected=id("workspace");
            if(!bearer)throw new Error("Sign in before selecting a workspace.");
            status("Checking workspace membership.");
            const membership=await api("/api/v1/workspaces/"+selected+"/membership","GET",undefined,false,selected);
            if(current!==generation)return;
            workspace=selected;
            render(membership,"Current membership");
            status("Workspace selected.");
          }catch(error){if(current===generation)errorStatus(error);}
        });
        function nextPage(rows,key,load){const note=document.createElement("p");note.textContent="Page contains "+rows.length+" records (limit 50).";el("results").append(note);if(rows.length===50){const button=document.createElement("button"),current=generation;button.textContent="Next page";button.addEventListener("click",async()=>{if(current!==generation)return;try{await load(rows[rows.length-1][key]);}catch{status("Next page unavailable. Refresh the list.");}});el("results").append(button);}}
        async function page(path,title,after){const rows=await api(base()+path+"?limit=50"+(after?"&after="+encodeURIComponent(after):""));render(rows,title);nextPage(rows,"id",cursor=>page(path,title,cursor));}
        for(const [name,path,title] of [["tasks","/backlog","Assigned and delegated work"],["admin-backlog","/backlog","Backlog with owner and status"],["runs","/runs","Run history"]])safeOn(name,()=>page(path,title));
        safeOn("balance",async()=>render(await api(base()+"/balance"),"Remaining credit"));
        async function members(after){const rows=await api(base()+"/members?limit=50"+(after?"&after="+encodeURIComponent(after):""));render(rows,"Workspace members");nextPage(rows,"principal",members);}
        async function sources(after){const query=new URLSearchParams({limit:"50"});if(after){query.set("afterConnection",after.connection);query.set("afterContainer",after.container);}const rows=await api(base()+"/work-sources?"+query);render(rows,"Integrations and verified mappings (first 50 per source; use View mappings for more)");nextPage(rows.map(row=>({...row,cursor:row})),"cursor",sources);}
        async function mappings(after){const connection=id("connection"),query=new URLSearchParams({container:el("container").value,limit:"50"});if(after)query.set("afterAccount",after);const rows=await api(base()+"/work-sources/"+connection+"/mappings?"+query);render(rows,"Verified source mappings");nextPage(rows,"account",mappings);}
        safeOn("members",()=>members());safeOn("sources",()=>sources());safeOn("mapping-list",()=>mappings());
        safeOn("task-show",async()=>render(await api(base()+"/backlog/"+id("task")),"Task source, revision and owner"));
        safeOn("run-start",async()=>{if(!el("run").value)el("run").value=crypto.randomUUID();render(await api(runPath()+"?mode="+encodeURIComponent(el("mode").value),"POST"),"Run submission");});
        safeOn("run-show",async()=>render(await api(runPath()),"Run status"));
        safeOn("run-graph",async()=>{
          const graph=await api(runPath()+"/graph");
          render(graph.stages.map(stage=>({role:stage.role,prerequisites:stage.prerequisites.join(", "),state:stage.state,
            provider:stage.provider,model:stage.model,funding:stage.funding,reason:stage.reason})),"Execution stages");
          for(const stage of graph.stages){
            const section=document.createElement("details"),summary=document.createElement("summary");
            summary.textContent=stage.role+" evidence";
            section.append(summary,detail({job:stage.job,dispatch:stage.dispatch,claims:stage.claims,
              plannedFunding:stage.plannedFunding,maximumUsd:stage.maximumUsd,resources:stage.resources,settlement:stage.settlement,settledAt:stage.settledAt,
              terminalConfirmed:stage.terminalConfirmed,inputDigest:stage.inputDigest,context:stage.context,
              routingEvidence:stage.routingEvidence,fallbackFrom:stage.fallbackFrom},"Stage evidence"));
            el("results").append(section);
          }
        });
        function clearObservations() {
          observationGeneration++;
          el("obs-results").replaceChildren();
          el("obs-status").textContent = "";
        }
        for (const name of ["obs-view","obs-from","obs-until","task","run"])
          el(name).addEventListener("input", clearObservations);
        function presentObservations(data,title) {
          if (Array.isArray(data)) { render(data,title,true,"obs-results"); return; }
          const scalars = {};
          for (const [name,value] of Object.entries(data)) {
            if (value && typeof value === "object") {
              presentObservations(value,fieldLabel(name));
            } else scalars[name] = value;
          }
          if (Object.keys(scalars).length) render(scalars,title,true,"obs-results");
        }
        function presentDimension(rows, key, title) {
          const root = el("obs-results"), label=document.createElement("label"), select=document.createElement("select");
          select.id="obs-dimension";label.htmlFor=select.id;label.textContent="Filter "+title.toLowerCase();
          for(const value of [...new Set(rows.map(row=>row[key]))].sort()){
            const option=document.createElement("option");option.value=value;option.textContent=fieldLabel(value);select.append(option);
          }
          const area=document.createElement("div");area.id="obs-dimension-rows";root.append(label,select,area);
          function draw(){
            const visible=rows.filter(row=>row[key]===select.value);render(visible,title,false,area.id);
            if(key==="provider")for(const cohort of new Set(visible.map(row=>row.cohort))) {
              if(typeof cohort!=="string" || !/^[0-9a-f]{64}$/i.test(cohort))continue;
              const open=document.createElement("button");open.textContent="Inspect my comparable runs for "+cohort.slice(0,12);
              open.addEventListener("click",()=>relatedRuns(null,{cohort}));area.append(open);
            }
          }
          select.addEventListener("change",draw); draw();
        }
        async function relatedRuns(after,filter={}) {
          clearObservations();const request=observationGeneration;
          try {
            const query=new URLSearchParams({from:el("obs-from").value,until:el("obs-until").value,...filter});
            if(after)query.set("after",after);
            const data=await api(base()+"/observability/runs?"+query,"GET",undefined,false);
            if(request!==observationGeneration)return;
            render(data.runs,"My runs in the selected UTC window",true,"obs-results");
            for(const row of data.runs) {
              if(!guid(row.task)||!guid(row.run))continue;
              const open=document.createElement("button");open.textContent="Investigate "+row.run;
              open.addEventListener("click",()=>{el("task").value=row.task;el("run").value=row.run;void investigate();});
              el("obs-results").append(open);
            }
            if(data.nextAfter && guid(data.nextAfter)) {
              const next=document.createElement("button");next.textContent="Next runs";
              next.addEventListener("click",()=>relatedRuns(data.nextAfter,filter));el("obs-results").append(next);
            }
          } catch {if(request===observationGeneration)el("obs-status").textContent="Run list unavailable or access denied.";}
        }
        el("obs-runs").addEventListener("click",()=>relatedRuns());
        async function dashboard() {
          clearObservations();
          const request = observationGeneration, view = el("obs-view").value;
          el("obs-status").textContent = "Loading dashboard…";
          try {
            const incidentView = view === "incidents" || view === "policies";
            const query = new URLSearchParams({from:el("obs-from").value,until:el("obs-until").value});
            const data = await api(base()+"/observability/"+view+(incidentView?"":"?"+query),"GET",undefined,false);
            if (request !== observationGeneration) return;
            if (incidentView) {
              if (!Array.isArray(data)) throw new Error();
              let display=data;
              if(view==="incidents") {
                const policies=await api(base()+"/observability/policies","GET",undefined,false);
                if(request!==observationGeneration)return;
                if(!Array.isArray(policies))throw new Error();
                display=data.map(row=>{
                  const policy=policies.find(p=>p.rule===row.rule && p.version===row.policyVersion);
                  return {...row,metric:policy?.metric??null,threshold:policy?.baseline?.threshold??policy?.threshold??null,
                    baselineValue:policy?.baseline?.expected??null,referenceSamples:policy?.baseline?.referenceSamples??null,
                    minimumSamples:policy?.minimumSamples??null,cohortTask:policy?.baseline?.task??null};
                });
              }
              render(display,view==="incidents"?"Alert and drift state":"Versioned policy baselines",true,"obs-results");
              if(view === "policies") for(const policy of data) {
                if(!guid(policy.rule))continue;
                if(guid(policy.baseline?.task)) {
                  const investigate=document.createElement("button");investigate.textContent="Inspect my runs for baseline task "+policy.baseline.task;
                  investigate.addEventListener("click",()=>relatedRuns(null,{task:policy.baseline.task}));el("obs-results").append(investigate);
                }
                const versions=document.createElement("button");versions.textContent="Changes to rule "+policy.rule;
                let after=0;
                versions.addEventListener("click",async()=>{
                  if(request!==observationGeneration)return;versions.disabled=true;
                  try {
                    const rows=await api(base()+"/observability/policies/"+policy.rule+"/versions?after="+after,"GET",undefined,false);
                    if(request!==observationGeneration)return;
                    render(rows,"Rule versions and authorship",true,"obs-results");
                    if(rows.length===32 && rows[31].policy.version>after) {
                      after=rows[31].policy.version;versions.textContent="More versions of "+policy.rule;versions.disabled=false;
                    }
                  } catch {if(request===observationGeneration)el("obs-status").textContent="Rule history unavailable.";}
                });el("obs-results").append(versions);
              }
              if (view === "incidents") for (const row of data) {
                if (!guid(row.rule) || !Number.isSafeInteger(row.revision)) continue;
                const history = document.createElement("button");
                history.textContent = "Delivery and transition history for "+row.rule;
                history.addEventListener("click", async () => {
                  if(request!==observationGeneration)return;
                  try {
                    const records = await api(base()+"/observability/incidents/"+row.rule+"/history","GET",undefined,false);
                    if (request === observationGeneration) render(records,"Incident history",true,"obs-results");
                  } catch { if (request === observationGeneration) el("obs-status").textContent="History unavailable."; }
                });
                el("obs-results").append(history);
                if (!["Open","Escalated"].includes(row.state)) continue;
                const ack = document.createElement("button");
                ack.textContent = "Acknowledge "+row.rule;
                ack.addEventListener("click", async () => {
                  if(request!==observationGeneration)return;
                  ack.disabled = true;
                  try {
                    await api(base()+"/observability/incidents/"+row.rule+"/ack?revision="+row.revision,"POST",undefined,false);
                    if (request === observationGeneration) await dashboard();
                  } catch { if (request === observationGeneration) el("obs-status").textContent="Reload the alert to check its current state."; }
                });
                el("obs-results").append(ack);
              }
              el("obs-status").textContent = "Current durable workspace records.";
            } else {
              if (data?.version!==1 || String(data.workspace).toLowerCase()!==workspace.toLowerCase() || data.view!==view || data.data==null) throw new Error();
              if((view==="financial" || view==="self-financial") && data.data.attribution?.length) {
                const {attribution,...summary}=data.data;
                presentObservations(summary,"Financial");
                presentDimension(attribution,"dimension","Cost attribution");
              } else if(view==="providers" && data.data.length) {
                presentDimension(data.data,"provider","Provider comparisons");
              } else presentObservations(data.data,fieldLabel(view));
              el("obs-status").textContent = data.source+" · "+data.fromUtc+" to "+data.untilUtc+" · observed "+data.asOfUtc+" · "+(data.coverage??"Coverage unavailable");
            }
          } catch {
            if (request === observationGeneration) {
              el("obs-results").replaceChildren();
              el("obs-status").textContent="Dashboard unavailable. Select up to 31 UTC days and check workspace administrator access.";
            }
          }
        }
        el("obs-load").addEventListener("click", dashboard);
        async function investigate(after=0) {
          clearObservations();
          const request = observationGeneration, task = id("task"), run = id("run");
          try {
            const value = await api(base()+"/observability/tasks/"+task+"/runs/"+run+"?after="+after,"GET",undefined,false);
            if (request !== observationGeneration) return;
            if (value.version!==1 || String(value.workspace).toLowerCase()!==workspace.toLowerCase() || String(value.task).toLowerCase()!==task.toLowerCase() || String(value.run).toLowerCase()!==run.toLowerCase() ||
                !Array.isArray(value.stages) || !Array.isArray(value.events)) throw new Error();
            render(value.stages.map(s=>({role:s.role,state:s.state,plannedOrScheduledProvider:s.provider,actualProvider:s.actualProvider??null,plannedFunding:s.plannedFunding,
              actualFunding:s.funding,claims:s.claims,dispatch:s.dispatch,settlement:s.settlement})),"Stage execution and funding",true,"obs-results");
            for (const stage of value.stages) {
              const section=document.createElement("details"),label=document.createElement("summary");
              label.textContent=stage.role+" evidence";section.append(label,detail(stage,"Execution and context receipts"));el("obs-results").append(section);
            }
            render({elapsedMs:value.elapsedMs??null},"Run elapsed time from committed admission to terminal state",true,"obs-results");
            render(value.timings??[],"Stage and queue timing from the database clock",true,"obs-results");
            render(value.effects??[],"Execution charges and usage",true,"obs-results");
            render(value.reviews??[],"Independent review decisions",true,"obs-results");
            if (value.candidate) render(value.candidate,"Candidate and executed checks",true,"obs-results");
            render(value.spans??[],"Recent execution spans (milliseconds) · "+(value.spans?.length??0)+" of "+(value.retainedSpans??"unknown")+" retained",true,"obs-results");
            render(value.events,"Committed run events",true,"obs-results");
            if (Number.isSafeInteger(value.nextAfter) && value.nextAfter>after) {
              const next=document.createElement("button"); next.textContent="Next event page";
              next.addEventListener("click",()=>investigate(value.nextAfter)); el("obs-results").append(next);
            }
            el("obs-status").textContent=value.source+" · "+value.state+" · revision "+value.revision;
            el("observability-title").scrollIntoView?.();
          } catch { if (request===observationGeneration) el("obs-status").textContent="Run investigation unavailable or access denied."; }
        }
        safeOn("run-investigate",()=>investigate());
        safeOn("run-output",async()=>render(await api(runPath()+"/output"),"Engineering output"));
        safeOn("history",async()=>render(await api(runPath()+"/history"),"Run history"));
        safeOn("continue",async()=>render(await api(runPath()+"/continue","POST"),"Run continuation"));
        async function loadQuestions(after){const rows=await api(base()+"/questions?limit=50"+(after?"&after="+encodeURIComponent(after):""));render(rows,"Outstanding questions");el("question-fields").replaceChildren();question=null;el("answer").disabled=true;for(const row of rows){const button=document.createElement("button");button.textContent="Answer questions for run "+row.run;button.addEventListener("click",()=>{question=row;el("task").value=row.task;el("run").value=row.run;el("question-fields").replaceChildren();const scope=document.createElement("p");scope.textContent="Answer applies only to task "+row.scope.task+", revision "+row.scope.revision+", question version "+row.version;el("question-fields").append(scope);for(const [index,gap] of row.gaps.entries()){const label=document.createElement("label"),input=document.createElement("textarea");input.id="answer-"+index;input.dataset.key=gap.key;input.maxLength=256;label.htmlFor=input.id;label.textContent=gap.question;el("question-fields").append(label,input);}el("answer").disabled=false;el("question-fields").querySelector("textarea")?.focus();});el("question-fields").append(button);}nextPage(rows,"run",loadQuestions);}
        safeOn("questions",()=>loadQuestions());
        safeOn("answer",async()=>{if(!question)throw new Error("Load the current question first.");const values=Object.fromEntries([...el("question-fields").querySelectorAll("textarea")].map(input=>[input.dataset.key,input.value]));render(await api("/api/v1/runs/"+question.run+"/clarification/answer","POST",{version:question.version,scope:question.scope,values}),"Scoped answer result");question=null;el("question-fields").replaceChildren();el("answer").disabled=true;});
        const digest=value=>typeof value==="string"&&/^[0-9A-Fa-f]{64}$/.test(value);
        function matchesReview(changes,publication,selection){
          const evidence=changes?.evidence,manifest=publication?.manifest,git=manifest?.git;
          const sameId=(left,right)=>typeof left==="string"&&typeof right==="string"&&guid(left)&&guid(right)&&left.toLowerCase()===right.toLowerCase();
          return !!(evidence&&manifest&&git&&digest(publication.digest)&&
            sameId(manifest.workspace,selection.workspace)&&sameId(manifest.task,selection.task)&&
            sameId(manifest.run,selection.run)&&sameId(evidence.run,selection.run)&&
            typeof evidence.taskRevision==="string"&&evidence.taskRevision.length>0&&evidence.taskRevision===manifest.taskRevision&&
            digest(evidence.diffDigest)&&evidence.diffDigest===manifest.diffDigest&&
            digest(changes.reportDigest)&&changes.reportDigest===manifest.reportDigest&&
            typeof git.repositoryKey==="string"&&git.repositoryKey.length>0&&
            evidence.baseRevisions&&Object.hasOwn(evidence.baseRevisions,git.repositoryKey)&&
            typeof git.baseCommit==="string"&&git.baseCommit.length>0&&evidence.baseRevisions[git.repositoryKey]===git.baseCommit);
        }
        safeOn("review",async()=>{review=approved=null;el("approval").checked=false;el("approve").disabled=el("publish").disabled=true;el("digest").value="";const path=runPath(),selection={workspace,task:id("task"),run:id("run")};const changes=await api(path+"/candidate/review");render(changes,"Candidate changes and check evidence");const manifest=await api(path+"/candidate/publication");if(!matchesReview(changes,manifest,selection)||path!==runPath())throw new Error("Review evidence changed or is incomplete. Refresh and review again before approving.");review={path,digest:manifest.digest};render(manifest,"Exact publication manifest",true);el("digest").value=manifest.digest;el("approve").disabled=false;});
        safeOn("approve",async()=>{if(!review||review.path!==runPath()||!el("approval").checked)throw new Error("Review the current exact manifest and select explicit approval.");const exact=review;await api(exact.path+"/candidate/publication/"+exact.digest+"/approve","POST");if(review!==exact||exact.path!==runPath())throw new Error("Review selection changed. Refresh before publishing.");approved={...exact};el("publish").disabled=false;status("Exact manifest approved. Publication has not been requested.");});
        safeOn("draft-reconcile",async()=>{
          const seal=el("recovery-digest").value.trim();
          if(!digest(seal))throw new Error("Enter the exact manifest digest from the original approval.");
          render(await api(runPath()+"/candidate/publication/"+seal+"/reconcile","POST"),"Draft recovery result");
        });
        safeOn("publish",async()=>{if(!approved||approved.path!==runPath()||!confirm("Publish a draft for approved manifest "+approved.digest+"?"))return;const intent=approved;approved=null;el("publish").disabled=true;render(await api(intent.path+"/candidate/publication/"+intent.digest+"/publish","POST"),"Publication result");});
        for(const name of ["task","run"])el(name).addEventListener("input",()=>{el("recovery-digest").value="";question=null;el("question-fields").replaceChildren();el("answer").disabled=true;review=approved=null;el("digest").value="";el("approval").checked=false;el("approve").disabled=el("publish").disabled=true;});
        for(const [name,path,title] of [["usage",()=>"/activity/self","My usage"],["admin-usage",()=>"/activity","Workspace usage and unresolved reconciliation"],["member-usage",()=>"/members/"+id("member")+"/activity","Member usage"]])safeOn(name,async()=>{const value=await api(base()+path()+period());render(value,title);if(value.modes){render(value.modes,"Mode totals (same API values)",true);const heading=document.createElement("h3");heading.textContent="Completed tasks by mode";el("results").append(heading);const maximum=Math.max(1,...value.modes.map(row=>row.distinctCompleted));for(const row of value.modes){const label=document.createElement("p"),bar=document.createElement("meter");label.textContent=modeLabel(row.mode)+": "+row.distinctCompleted+" completed tasks";bar.min=0;bar.max=maximum;bar.value=row.distinctCompleted;bar.setAttribute("aria-label",label.textContent);el("results").append(label,bar);}}});
        async function loadRecovery(after){
          clearRecovery();
          const rows=await api(base()+"/reconciliation?limit=50"+(after?"&after="+after:""));
          recoveryCases=rows;
          for(const item of rows){const option=document.createElement("option");option.value=item.job;option.textContent=item.job+" · "+item.reason;el("recovery-case").append(option);}
          el("recovery-next").disabled=rows.length<50;el("recovery-apply").disabled=rows.length===0;
          status(rows.length?"Select an execution to apply its recorded receipt.":"No unresolved executions on this page.");
        }
        safeOn("recovery-load",()=>loadRecovery(null));
        safeOn("recovery-next",()=>loadRecovery(recoveryCases.at(-1)?.job));
        safeOn("recovery-apply",async()=>{
          const item=recoveryCases.find(c=>c.job===el("recovery-case").value);
          if(!item||!guid(item.job)||!guid(item.dispatch)||!Number.isSafeInteger(item.version))throw new Error("Refresh the unresolved executions.");
          clearRecovery();
          const result=await api(base()+"/reconciliation/"+item.job+"/receipts/"+item.dispatch+"?version="+item.version,"POST");
          render(result,"Recorded receipt resolution");
        });
        safeOn("member-balance",async()=>{credit=null;const member=id("member");const value=await api(base()+"/members/"+member+"/balance");credit={member,version:value.version};el("credit").disabled=false;render(value,"Credit before change and version");});
        el("member").addEventListener("input",()=>{credit=null;el("credit").disabled=true;});
        safeOn("credit",async()=>{if(!credit||credit.member!==id("member"))throw new Error("Load the current member credit first.");const amount=el("usd").value.trim();if(amount&&!/^\d{1,13}(\.\d{1,6})?$/.test(amount))throw new Error("Use a non-negative USD amount with at most six decimals.");const normalize=s=>s.replace(/^0+(?=\d)/,"").replace(/(\.\d*?)0+$/,"$1").replace(/\.$/,"");if(amount&&normalize(String(Number(amount)))!==normalize(amount))throw new Error("This amount cannot be represented exactly by this client. Use a smaller value.");const current=credit;credit=null;el("credit").disabled=true;const value=await api(base()+"/members/"+current.member+"/credit-adjustments","POST",{version:current.version,operation:crypto.randomUUID(),change:Number(el("credit-change").value),usd:amount?Number(amount):null,reason:el("reason").value});render(value,"Credit before and after (server result)");});
        safeOn("mapping",async()=>{const principal=el("mapping-principal").value.trim();if(principal&&!guid(principal))throw new Error("Enter a verified principal ID.");const version=el("mapping-version").value;if(!/^\d+$/.test(version))throw new Error("Load the current mapping version first.");const query=new URLSearchParams({container:el("container").value,account:el("account").value,version});if(principal)query.set("verifiedPrincipal",principal);render(await api(base()+"/work-sources/"+id("connection")+"/mapping?"+query,"PUT"),"Source mapping result");});
        function clearReports(){reportGeneration++;el("report-results").replaceChildren();el("report-status").textContent="Reporting has not been requested.";}
        for(const name of ["report-week","report-scope","report-member"])el(name).addEventListener("input",()=>{clearReports();clearOutcome();});
        const finiteMetric=value=>typeof value==="number"&&Number.isFinite(value)&&value>=0;
        function reportChart(rows,title,read,label){const root=el("report-results"),heading=document.createElement("h3");heading.textContent=title;root.append(heading);const values=rows.map(row=>row.report?read(row.report):null),maximum=Math.max(1,...values.filter(finiteMetric));for(let index=0;index<rows.length;index++){const row=rows[index],value=values[index],description=document.createElement("p");description.textContent=row.week+": "+(finiteMetric(value)?label(row.report):row.state==="suppressed"?"Suppressed — no counts disclosed.":row.report?"Unavailable — "+row.report.metering.state+"; no comparable ratio.":"Unavailable.");root.append(description);if(finiteMetric(value)){const bar=document.createElement("meter");bar.min=0;bar.max=maximum;bar.value=value;bar.setAttribute("aria-label",title+" · "+description.textContent);root.append(bar);}}}
        function presentReports(rows,scope){
          render(rows.map(row=>({week:row.week,state:row.state,scope:row.scope,subject:row.subject,releaseId:row.releaseId,metricVersion:row.report?.version??null,fromUtc:row.report?.fromUtc??null,toUtc:row.report?.toUtc??null,asOfUtc:row.report?.asOfUtc??null,watermarkUtc:row.report?.watermarkUtc??null,provisional:row.report?.provisional??null,coverage:row.report?.coverage??"Suppressed"})),"Reporting period, coverage and freshness",false,"report-results");
          if(scope==="aggregate"){
            reportChart(rows,"Weekly adoption",r=>r.adoption.activeHumans,r=>r.adoption.activeHumans+" / "+r.adoption.eligibleHumans+" eligible humans active");
            reportChart(rows,"Weekly repeat use",r=>r.adoption.repeatActiveHumans,r=>r.adoption.repeatActiveHumans+" / "+r.adoption.repeatEligibleHumans+" previously active eligible humans returned");
          }else{
            reportChart(rows,"Weekly accepted outcomes",r=>r.outcomes.accepted,r=>r.outcomes.accepted+" / "+r.outcomes.admitted+" admitted tasks accepted; "+r.outcomes.open+" open, "+r.outcomes.rejected+" rejected, "+r.outcomes.cancelled+" cancelled");
            reportChart(rows,"Weekly tokens per accepted task",r=>r.metering.tokensPerAcceptedTask,r=>r.metering.tokensPerAcceptedTask+" tokens per accepted task; "+r.metering.knownAttempts+" / "+r.metering.expectedAttempts+" attempts metered ("+r.metering.state+")");
          }
          for(const row of rows){if(!row.report)continue;render(row.report,"Week "+row.week+" — exact authorised API measures",true,"report-results");for(const task of row.report.tasks??[]){if(!guid(task.task))continue;const inspect=document.createElement("button");inspect.textContent="Inspect task "+task.task;inspect.addEventListener("click",()=>{el("report-task").value=task.task;void loadOutcome();});el("report-results").append(inspect);}if(row!==rows[rows.length-1])continue;const heading=document.createElement("h3");heading.textContent="Week "+row.week+" — suggested next steps";el("report-results").append(heading);if(!row.report.suggestions.length){const empty=document.createElement("p");empty.textContent="Not enough evidence for a suggestion.";el("report-results").append(empty);}for(const suggestion of row.report.suggestions){const card=document.createElement("article"),title=document.createElement("h4");title.textContent=suggestion.ruleId;card.append(title,detail({observation:suggestion.observation,affectedTasks:suggestion.affectedTasks,denominator:suggestion.denominator,action:suggestion.action,limitation:suggestion.limitation,followUp:suggestion.followUp,tasks:suggestion.tasks,evidence:suggestion.evidence},"Suggested action and supporting evidence"));el("report-results").append(card);}}
        }
        async function loadReports(){clearOutcome();const attempt=++reportGeneration;el("report-results").replaceChildren();el("report-status").textContent="Loading four fixed UTC weeks…";try{
          const week=el("report-week").value,date=new Date(week+"T00:00:00Z"),scope=el("report-scope").value;
          if(!/^\d{4}-\d{2}-\d{2}$/.test(week)||Number.isNaN(date.getTime())||date.toISOString().slice(0,10)!==week||date.getUTCDay()!==1)throw new Error("Select a Monday UTC week.");
          const suffix=scope==="self"?"self":scope==="aggregate"?"aggregate":scope==="member"?"members/"+id("report-member"):null;
          if(!suffix)throw new Error("Choose a report scope.");const rows=[];
          for(let previous=3;previous>=0;previous--){const selected=new Date(date.getTime()-previous*7*86400000).toISOString().slice(0,10);const envelope=await api(base()+"/reports/"+suffix+"?week="+selected,"GET",undefined,false);if(attempt!==reportGeneration)return;
            if(!envelope||!["current","frozen","suppressed"].includes(envelope.state)||envelope.scope!==scope||envelope.state==="suppressed"&&envelope.report!==null||envelope.state!=="suppressed"&&(!envelope.report||!Array.isArray(envelope.report.suggestions)||envelope.report.suggestions.length>5))throw new Error("Invalid reporting response.");
            if(envelope.report&&(typeof envelope.report.workspace!=="string"||envelope.report.workspace.toLowerCase()!==workspace.toLowerCase()||new Date(envelope.report.fromUtc).getTime()!==new Date(selected+"T00:00:00Z").getTime()||new Date(envelope.report.toUtc).getTime()!==new Date(selected+"T00:00:00Z").getTime()+7*86400000))throw new Error("Invalid reporting scope.");
            if(scope==="aggregate"&&envelope.subject!==null||scope==="member"&&String(envelope.subject).toLowerCase()!==id("report-member").toLowerCase())throw new Error("Invalid reporting subject.");rows.push({week:selected,...envelope});}
          if(attempt!==reportGeneration)return;presentReports(rows,scope);el("report-status").textContent="Reports shown exactly as authorised by the server. Suppressed or incomplete values are not zero. No execution permission changed.";
        }catch(error){if(attempt!==reportGeneration)return;el("report-results").replaceChildren();el("report-status").textContent=error instanceof Error&&error.message==="Select a Monday UTC week."?error.message:"Reporting unavailable, denied or changed. Execution and review controls are unchanged.";}}
        el("report-load").addEventListener("click",loadReports);
        el("self-cost").addEventListener("click",async()=>{
          clearReports();const request=reportGeneration;
          try {
            const cost=await api(base()+"/reports/self/financial?week="+encodeURIComponent(el("report-week").value),"GET",undefined,false);
            if(request!==reportGeneration)return;
            render(cost,"Cost per explicitly accepted task",false,"report-results");
            el("report-status").textContent="Personal reviewed outcome cohort.";
          } catch { if(request===reportGeneration)el("report-status").textContent="Personal reviewed cost is unavailable."; }
        });
        function clearOutcome(){outcomeGeneration++;outcomeReview=null;el("outcome-results").replaceChildren();el("outcome-run").replaceChildren();el("outcome-supersedes").value="";el("outcome-rework").checked=false;el("outcome-confirmed").checked=false;el("outcome-disposition").value="";el("outcome-save").disabled=true;el("outcome-status").textContent="";}
        el("report-task").addEventListener("input",clearOutcome);
        async function loadOutcome(){clearOutcome();const attempt=outcomeGeneration;try{const task=id("report-task"),data=await api(base()+"/reports/tasks/"+task,"GET",undefined,false);if(attempt!==outcomeGeneration)return;if(!data||!Number.isSafeInteger(data.revision)||data.revision<0||!Array.isArray(data.runs)||!Array.isArray(data.outcomes))throw new Error("Invalid outcome metadata.");render(data,"Current outcome history and review bindings",false,"outcome-results");for(const run of data.runs){if(!guid(run.run))throw new Error("Invalid run metadata.");const option=document.createElement("option");option.value=run.run;option.textContent=modeLabel(run.mode)+" · "+run.taskRevision+" · "+run.run;el("outcome-run").append(option);}outcomeReview={task,data,operation:crypto.randomUUID()};el("outcome-save").disabled=data.runs.length===0;el("outcome-status").textContent=data.runs.length?"Review the evidence, choose the exact run and outcome, and confirm explicitly.":"No currently accessible run is available for confirmation.";}catch{if(attempt!==outcomeGeneration)return;clearOutcome();el("outcome-status").textContent="Outcome history is unavailable or not authorised. No execution permission changed.";}}
        el("outcome-load").addEventListener("click",loadOutcome);
        el("outcome-save").addEventListener("click",async()=>{const current=outcomeReview,attempt=outcomeGeneration;try{if(!current||current.task!==id("report-task")||!el("outcome-confirmed").checked)throw new Error();const selected=current.data.runs.find(run=>run.run===el("outcome-run").value),disposition=el("outcome-disposition").value,prior=el("outcome-supersedes").value.trim();if(!selected||!["Accepted","Rejected","Cancelled"].includes(disposition)||prior&&!guid(prior))throw new Error();el("outcome-save").disabled=true;const result=await api(base()+"/reports/tasks/"+current.task+"/outcomes","POST",{operation:current.operation,expectedRevision:current.data.revision,run:selected.run,candidateDigest:selected.candidateDigest??null,reportDigest:selected.reportDigest??null,disposition,supersedes:prior||null,materialRework:el("outcome-rework").checked},false);if(attempt!==outcomeGeneration)return;outcomeReview=null;el("outcome-confirmed").checked=false;render(result,"Outcome confirmation receipt",true,"outcome-results");clearReports();el("outcome-status").textContent="Reviewed outcome recorded. Publication was not approved. Reload reports to inspect current permitted measures.";}catch{if(attempt!==outcomeGeneration)return;el("outcome-save").disabled=true;el("outcome-status").textContent="Outcome was not confirmed by this response. Reload history and review current evidence before another decision.";}});
        window.addEventListener("pagehide",logout);
        const today=new Date();el("obs-from").value=new Date(today.getTime()-6*86400000).toISOString().slice(0,10);el("obs-until").value=new Date(today.getTime()+86400000).toISOString().slice(0,10);const monday=new Date(Date.UTC(today.getUTCFullYear(),today.getUTCMonth(),today.getUTCDate()-((today.getUTCDay()+6)%7)));el("report-week").value=monday.toISOString().slice(0,10);el("to").value=today.toISOString().slice(0,10);el("from").value=new Date(today.getTime()-7*86400000).toISOString().slice(0,10);
        """;
}
