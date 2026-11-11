# Game UI Fastlane

Default production profile for medium/large game UI projects when visual quality must be preserved.

## Goal

Reduce wall-clock time by cutting approval pauses, repeated context loading and deterministic rework. Do not reduce model quality or skip the final visual gate.

## Core rules

1. One GPU queue owner. Never submit concurrent ComfyUI jobs on a 12GB card.
2. One global contract writer. Page/component agents write fragments, not shared manifests.
3. Four approval gates, not one gate per file.
4. MOSS creates text-free page bases; runtime text is composed by code.
5. Component masters are generated once; simple states are derived deterministically.
6. Deterministic delivery steps run in one pipeline and receive one final approval.
7. Every stage writes a small handoff file; agents do not re-read the full project history.

## Agent topology

```text
A0 Orchestrator / Contract Owner
├─ A1 Page Agent
├─ A2 Component Agent
├─ A3 Visual QA
└─ A4 Release Pipeline
        ↑
   one GPU Operator
```

- A0 owns queue state, approvals and final contract merge.
- A1 prepares page prompts, layout references and page-label YAML.
- A2 prepares component masters and state-derivation rules.
- A3 is read-only and never approves its own generation.
- A4 runs local deterministic scripts only.
- GPU Operator is the only role allowed to call ComfyUI.

Small projects may use A0 + GPU Operator + one QA agent.

## Four gates

### G1: Scope and product

Approve together:

- GDD, PRD, interaction
- screen map and screen IDs
- target platform, aspect ratio, minimum resolution
- explicit out-of-scope pages

### G2: Visual base

Approve together:

- style contract
- one hero/base page
- positive and negative prompt rules
- text-overlay strategy
- initial 9-slice policy

After G2, common components may start immediately. They do not need to wait for all pages.

### G3: Batch visuals

Approve together:

- remaining pages as a contact sheet plus 1280x720 previews
- common component master matrix
- 9-slice stretch previews
- automated QA report and exception list

The user should be able to approve the whole batch or name only exceptions.

### G4: Final delivery

Approve together:

- target-size component exports
- sprite sheet and PNG ZIP
- Atlas and engine JSON
- delivery manifest
- strict validation result

## Page pipeline

1. Build one hero page at 1MP using a locked seed.
2. Approve style, layout, primary action and overlay strategy.
3. Prepare remaining page prompts and `page-labels.yaml` files in parallel.
4. Generate remaining page bases in one serial batch.
5. Compose text with `compose_pages.py`, not a full image model rerun.
6. Produce 1280x720 previews and a contact sheet.
7. Only regenerate pages with structural visual failures.
8. If 1920x1080 is the delivery target, rerender final bases once at that size; never upscale a 1360px approval image as the final asset.

Recommended defaults:

- page composition and approval: 1MP, 25 steps
- keep the approved seed for all pages in the same style batch
- no text baked into generated pages
- text, numerals, small labels and button copy rendered deterministically

## Component pipeline

1. Freeze component IDs, states, target sizes and slice types.
2. Generate component masters, one family at a time.
3. Derive simple states with local operations:
   - hover: brightness, rim light, restrained glow
   - pressed: inner shadow and 1-2px offset
   - selected: copper outline and stronger state marker
   - disabled: grayscale and alpha reduction
   - loading: deterministic indicator
   - new/claimed/locked: badge or overlay
4. Use Qwen edit only when silhouette or semantic symbol must change.
5. Use `nine_slice_preview.py` to produce min/reference/max stretch previews.
6. Use `asset_lint.py` to catch technical errors before human review.
7. Keep final state files independent even when a family board is used for exploration.

## Deterministic release pipeline

Use `release_all.py` after G3 approval:

```powershell
python <game-ui-comfyui>/runtime/scripts/release_all.py specs/<project-id> --force
```

It runs available local stages in order:

```text
target-size export → sprite pack → Atlas → engine JSON → handoff ZIP → asset lint → strict validation
```

If a project does not use one stage, pass `--skip <stage>`.

Do not create separate approval gates for target-size export, sprite ZIP, Atlas and engine JSON. These are deterministic transforms; one final approval is enough.

## Context handoff

Each stage writes `runs/current-handoff.yaml` with:

- phase and status
- approved asset IDs
- key model/seed/resolution values
- open issues
- next action
- minimal file list for the next stage

Keep agent context small. Read the handoff and only the relevant contract sections, not the entire project history.

## Run ledger

Use `comfyui_ui.py batch --run-ledger <path>` to append JSONL records with:

- asset name and mode
- duration
- prompt id/hash
- seed and steps
- output path
- success/failure

This makes reruns resumable and prevents blind full-batch regeneration.

## Failure policy

- API or queue failure: retry once.
- Composition failure: change the layout reference, maximum two structural retries.
- Local symbol or shape failure: edit the affected component only.
- Text or contrast failure: change overlay code, not the base image.
- Cutout failure: rerun cutout only.
- 9-slice failure: adjust margins, not the source image.
- Two consecutive failures: stop and report the blocker.

## Quality gates that must remain

- hero page style and primary action
- 1280x720 text readability
- transparency, clipping and magenta residue checks
- 9-slice stretch review
- Atlas overlap/bounds check
- engine JSON consistency
- ZIP integrity
- final strict validation

## Do not do

- concurrent ComfyUI submissions on one 12GB GPU
- lower MOSS/Flux steps just to save a few seconds
- upscale a low-resolution preview into the final page
- regenerate a whole page to fix text alignment
- regenerate all component states when only color/alpha changed
- use different random seeds for states in the same component family
- auto-approve 9-slice margins without a stretch preview
- let multiple agents write the same global manifest
- treat JSON handoff as native engine project files
