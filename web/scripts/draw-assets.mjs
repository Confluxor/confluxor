import { writeFileSync } from "node:fs";
import { deployments } from "../src/content/product.ts";

const ink = "#16382a";
const green = "#205b45";
const grid =
  '<defs><pattern id="grid" width="12" height="12" patternUnits="userSpaceOnUse"><path d="M12 0H0V12" fill="none" stroke="#ccddd0"/></pattern><marker id="arrow" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto"><path d="M2 1 6 4 2 7" fill="none" stroke="#27513e" stroke-width="1.4"/></marker></defs>';
const mono = "Menlo,Consolas,monospace";
function label(x, y, content, options = "") {
  return `<text x="${x}" y="${y}" ${options}>${content}</text>`;
}
function box(x, y, w, h, value, strong = false) {
  const lines = [].concat(value);
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="5" fill="${strong ? green : "#f7fbf5"}" stroke="${ink}"/>${lines.map((line, i) => label(x + w / 2, y + h / 2 + 5 + (i - (lines.length - 1) / 2) * 17, line, `text-anchor="middle" fill="${strong ? "#fff" : ink}"`)).join("")}`;
}
const line = (path, arrow = true, dashed = false) =>
  `<path d="${path}" fill="none" stroke="#27513e" stroke-width="1.6"${dashed ? ' stroke-dasharray="5 4"' : ""}${arrow ? ' marker-end="url(#arrow)"' : ""}/>`;
function svg(width, height, content, background = "#e8f1e8") {
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${width} ${height}" width="${width}" height="${height}">${grid}<rect width="100%" height="100%" fill="${background}"/><rect width="100%" height="100%" fill="url(#grid)"/><g font-family="${mono}" font-size="14" font-weight="700" fill="${ink}">${content}</g></svg>\n`;
}
function write(file, width, height, content) {
  writeFileSync(
    new URL(`../public/${file}.svg`, import.meta.url),
    svg(width, height, content),
  );
}

const system = [
  label(27, 34, "SYSTEM ARCHITECTURE", 'letter-spacing="2" fill="#205b45"'),
  line("M176 79H192Q205 79 205 92V136Q205 145 215 145H244"),
  line("M176 145H244"),
  line("M176 211H192Q205 211 205 198V154Q205 145 215 145", false),
  line("M398 145H414Q424 145 424 135V110Q424 101 434 101H449"),
  line("M398 145H414Q424 145 424 155V180Q424 189 434 189H449"),
  line("M566 101H578Q587 101 587 111V135Q587 145 597 145H606"),
  line("M566 189H578Q587 189 587 179V155Q587 145 597 145", false),
  box(28, 59, 148, 40, "Work item"),
  box(28, 125, 148, 40, "Policy"),
  box(28, 191, 148, 40, "Provider route"),
  box(246, 112, 152, 66, ["ORCHESTRIX", "CORE"], true),
  box(451, 80, 115, 42, "Verification"),
  box(451, 168, 115, 42, "Review"),
  box(608, 124, 72, 42, "Evidence"),
  '<path d="M28 252H680" stroke="#a4bdae"/>',
  label(28, 275, "AUTHORISED INPUTS", 'font-size="11" letter-spacing="1.2"'),
  label(
    680,
    275,
    "ATTRIBUTABLE OUTCOMES",
    'text-anchor="end" font-size="11" letter-spacing="1.2"',
  ),
];
write("diagrams/system", 700, 290, system.join(""));

const topologyRoutes = {
  local: { heading: "LOCAL CONTROL PLANE", flow: [0, 1, 2], branch: [1, 3] },
  "optional-portal": {
    heading: "OPTIONAL CLIENT",
    flow: [0, 1, 2],
    branch: [1, 3],
  },
  team: { heading: "SHARED CONTROL PLANE", flow: [0, 1, 2, 3] },
};
for (const { id, items } of deployments) {
  const { heading, flow, branch } = topologyRoutes[id];
  const centers = [98, 266, 434, 602];
  const paths = flow
    .slice(1)
    .map((to, i) => line(`M${centers[flow[i]] + 69} 89H${centers[to] - 70}`));
  if (branch)
    paths.push(
      line(`M${centers[branch[0]]} 113V134H${centers[branch[1]]}V115`),
    );
  write(
    `diagrams/${id}`,
    700,
    154,
    [
      label(27, 35, heading, 'letter-spacing="2"'),
      ...paths,
      ...items.map((item, i) =>
        box(centers[i] - 69, 65, 138, 48, item, i === 1),
      ),
    ].join(""),
  );
}

const flows = {
  workflow: {
    title: "REPRESENTATIVE ENGINEERING WORKFLOW",
    nodes: [
      "Admit work",
      "Route + reserve",
      "Execute stages",
      "Verify + review",
    ],
    below: ["Clarification", "Allowed effects", "Evidence"],
    edges: [
      ["M167 84H198"],
      ["M343 84H370"],
      ["M516 84H548"],
      ["M430 106V142H105V163", true, true],
      ["M105 165V145H96V108", true, true],
      ["M606 108V131H350V163"],
      ["M421 188H514"],
    ],
  },
  governance: {
    title: "CANDIDATE AND PUBLICATION BOUNDARY",
    nodes: [
      "Isolated Build",
      "Exact candidate",
      "Protected checks",
      "Human review",
    ],
    below: ["Retained evidence", "Exact approval", "Draft publication"],
    edges: [
      ["M167 84H198"],
      ["M343 84H370"],
      ["M516 84H548"],
      ["M603 108V135H350V163"],
      ["M421 188H514"],
      ["M278 188H183"],
      ["M445 107V139H108V163", true, true],
    ],
  },
  signals: {
    title: "SCOPED OPERATIONAL AND OUTCOME SIGNALS",
    nodes: ["Scheduler", "Provider usage", "Review outcomes", "Durable store"],
    below: ["Optional export", "Scoped views", "Incidents"],
    edges: [
      ["M105 107V126H601V107"],
      ["M267 107V126", false],
      ["M437 107V126", false],
      ["M350 126V163"],
      ["M278 188H183", true, true],
      ["M421 188H514"],
    ],
  },
};
for (const [id, { title, nodes, below, edges }] of Object.entries(flows)) {
  write(
    `diagrams/${id}`,
    700,
    234,
    [
      label(27, 33, title, 'letter-spacing="1.5"'),
      ...edges.map(([path, arrow, dashed]) => line(path, arrow, dashed)),
      ...nodes.map((item, i) => box(25 + i * 174, 62, 142, 44, item, i === 1)),
      ...below.map((item, i) => box(35 + i * 240, 165, 145, 44, item, i === 1)),
    ].join(""),
  );
}

const portal = [
  {
    slug: "admin",
    name: "Admin",
    title: "Installation overview",
    nav: [
      "Overview",
      "Providers",
      "Models and routing",
      "Workspaces",
      "Users",
      "Governance",
    ],
    rows: [
      ["Provider configuration", "Identity, model and route eligibility"],
      ["Workspace controls", "Membership, authority and allowances"],
      ["Operational evidence", "Incidents, quality and recovery"],
    ],
  },
  {
    slug: "user",
    name: "User",
    title: "Engineering workspace",
    nav: [
      "My work",
      "Executions",
      "Clarification",
      "Candidate review",
      "Costs",
      "Quality",
    ],
    rows: [
      ["Engineering workflows", "Analyze · Assist · Build"],
      ["Review and decisions", "Clarification, checks and exact approval"],
      ["My usage and evidence", "Execution history, cost and quality"],
    ],
  },
];
for (const view of portal) {
  write(
    `images/portal-${view.slug}`,
    640,
    360,
    [
      '<rect x="24" y="24" width="592" height="312" rx="10" fill="#fafcf8" stroke="#7c9e8a"/><path d="M24 71H616M179 71V336" stroke="#9cb4a4"/>',
      '<g transform="translate(39 35)" fill="none" stroke="#247754" stroke-width="2"><rect width="17" height="17" rx="2"/><rect x="8" y="7" width="17" height="17" rx="2"/></g>',
      label(
        76,
        53,
        "Orchestrix Portal",
        'font-family="Arial,sans-serif" font-size="19"',
      ),
      box(522, 35, 74, 25, view.name, true),
      label(
        200,
        107,
        view.title,
        'font-family="Arial,sans-serif" font-size="25"',
      ),
      ...view.nav.map(
        (item, i) =>
          `${i === 0 ? '<rect x="36" y="85" width="130" height="30" rx="4" fill="#e0efe5"/>' : ""}${label(46, 104 + 34 * i, item, 'font-family="Arial,sans-serif" font-size="13"')}`,
      ),
      ...view.rows.map(
        ([title, note], i) =>
          `<rect x="201" y="${126 + 62 * i}" width="393" height="53" rx="5" fill="#f3f8f2" stroke="#a7bcad"/>${label(217, 148 + 62 * i, title, 'font-family="Arial,sans-serif" font-size="16"')}${label(217, 166 + 62 * i, note, 'font-family="Arial,sans-serif" font-size="12" font-weight="400"')}`,
      ),
    ].join(""),
  );
}
write(
  "images/share",
  1200,
  630,
  '<path d="M80 304h104v-99H80zm55 50h104v-99H135z" fill="none" stroke="#205b45" stroke-width="13" stroke-linejoin="round"/><text x="286" y="328" font-family="Arial,sans-serif" font-weight="700" font-size="132">Orchestrix</text><text x="290" y="402" font-family="Arial,sans-serif" font-size="36">Engineering orchestration</text>',
);
