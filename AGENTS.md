# Game UI Studio Agent Notes

## 统一运行路径

- 面向用户的正常启动程序固定为：`studio/dist/host/GameUIStudioHost.exe`。
- 禁止让用户运行 `studio/host/GameUIStudio.Host/bin/Debug`、`bin/Release`、测试项目 `bin` 或其他历史构建目录中的中间产物。
- 代码改动后，先运行 `powershell -ExecutionPolicy Bypass -File studio/build/build_host.ps1`，再让用户启动上述标准路径。
- 面向分发的压缩包固定为：`studio/dist/GameUIStudioHost-win-x64.zip`。
- `dotnet run` 仅用于开发调试，不作为用户日常运行方式的说明。