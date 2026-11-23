# Game UI Studio Windows Installer

## Build

```powershell
powershell -ExecutionPolicy Bypass -File studio\build\build_installer.ps1
```

The installer bundles:

- `GameUIStudioHost.exe` and Web workbench
- client bundles and skills
- bundled ComfyUI runtime without models
- Qwen-Image 2.1 workflows

Models are not bundled. The installer uses `<install directory>\models` and creates a junction from the bundled ComfyUI runtime to that directory.

## Default paths

- Install directory: `%LOCALAPPDATA%\Programs\GameUIStudio`
- Model directory: `<install directory>\models`
- Data/config: `%LOCALAPPDATA%\GameUIStudio`

## Model pack

Extract the model pack into the model directory selected during installation, or point the installer to an existing model directory.
