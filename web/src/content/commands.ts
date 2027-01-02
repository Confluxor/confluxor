export const commands = {
  probe: {
    title: "Validate a source checkout",
    code: "python3 -I -B scripts/check-portable.py check",
    claim: "source",
    where: "Repository root · Bash",
  },
  worker: {
    title: "Start the reference heartbeat worker",
    code: "dotnet restore src/Confluxor.Worker\nDOTNET_hostBuilder__reloadConfigOnChange=false dotnet run --project src/Confluxor.Worker --no-restore --no-launch-profile",
    claim: "source",
    where: "Repository root · Bash",
  },
  doctor: {
    title: "Inspect the offline environment",
    code: "bash scripts/doctor.sh --offline",
    claim: "source",
    where: "Repository root · Bash",
  },
  pack: {
    title: "Pack the CLI from source",
    code: "dotnet pack tools/ConfluxorCli/ConfluxorCli.csproj -o ./confluxor-packages\ndotnet tool install Confluxor.Engineer.Cli --add-source ./confluxor-packages --tool-path ./confluxor-tools\n./confluxor-tools/confluxor help",
    claim: "cli",
    where: "Repository root · Bash",
  },
  login: {
    title: "Open an interactive session",
    code: "confluxor login registration.json",
    claim: "cli",
    where: "Shell",
  },
  work: {
    title: "Select a workspace and start Analyze",
    code: "workspace WORKSPACE_UUID\ntask list\nrun start TASK_UUID RUN_UUID Analyze\nrun show TASK_UUID RUN_UUID\nrun graph TASK_UUID RUN_UUID\nquestions list",
    claim: "cli",
    where: "Confluxor session",
  },
  observe: {
    title: "Inspect run and personal usage",
    code: "observe run TASK_UUID RUN_UUID\nbalance\nusage 2026-01-01T00:00:00Z 2026-01-08T00:00:00Z\nobserve self-financial 2026-01-01 2026-01-08",
    claim: "cli",
    where: "Confluxor session",
  },
  recovery: {
    title: "Inspect unresolved settlements",
    code: "recovery list",
    claim: "cli",
    where: "Confluxor admin session",
  },
  review: {
    title: "Inspect an exact candidate",
    code: "candidate show TASK_UUID RUN_UUID\ncandidate manifest TASK_UUID RUN_UUID",
    claim: "cli",
    where: "Confluxor session",
  },
} as const;

export const channels = [
  {
    id: "source",
    label: "Source checkout",
    title: "Developer source workflow",
    description:
      "These commands are documented for existing checkout workflows. They do not install a released package.",
  },
  {
    id: "native",
    label: "Native packages",
    title: "Native installation",
    description:
      "Native packages are limited to approved installations. Supported platforms and package identifiers require release evidence.",
  },
  {
    id: "archive",
    label: "Release archives",
    title: "Release archives",
    description:
      "Versioned archives and integrity information require approved release artifacts.",
  },
  {
    id: "container",
    label: "Containers",
    title: "Container distribution",
    description:
      "Development container configurations have scoped evidence. A supported distribution channel requires release qualification.",
  },
] as const;
