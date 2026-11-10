import { resolve } from "node:path";
import { syncSkills, syncUsage } from "./sync";
import type { SyncOptions } from "./sync";

function parseArgs(argv: string[]): SyncOptions {
  let client: SyncOptions["client"] = "auto";
  let home: string | undefined;
  let source: string | undefined;
  let force = false;
  let dryRun = false;
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--client") client = argv[++index] as SyncOptions["client"];
    else if (arg === "--home") home = resolve(argv[++index] ?? "");
    else if (arg === "--source") source = argv[++index];
    else if (arg === "--force") force = true;
    else if (arg === "--dry-run") dryRun = true;
    else if (arg === "--json") continue;
    else if (arg === "-h" || arg === "--help") {
      console.log(syncUsage());
      process.exit(0);
    } else throw new Error(`unknown argument: ${arg}`);
  }
  if (!["codex", "cursor", "both", "auto"].includes(client)) throw new Error("--client must be codex, cursor, both, or auto");
  return { client, home, source, force, dryRun };
}

export async function main(argv = process.argv.slice(2)): Promise<number> {
  try {
    const report = await syncSkills(parseArgs(argv));
    console.log(JSON.stringify(report, null, 2));
    return 0;
  } catch (error) {
    console.error(JSON.stringify({ ok: false, stage: "sync", error: (error as Error).message }, null, 2));
    return 1;
  }
}
