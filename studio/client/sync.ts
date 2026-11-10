#!/usr/bin/env bun
import { main } from "./src/sync-cli";

if (import.meta.main) process.exit(await main());
