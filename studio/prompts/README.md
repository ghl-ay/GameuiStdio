# Client Install Prompts

The Windows host generates prompts dynamically from `client-dist/catalog.json` and the current ComfyUI URL. Static copies are intentionally not committed because the LAN URL, token, archive checksum and target client must be filled at runtime.

Prompt generation is covered by `tests/test_studio_bundle.py` and the host `ClientPromptTests`.
