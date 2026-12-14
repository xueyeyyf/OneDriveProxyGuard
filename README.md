# OneDrive 代理守护

这是一个供 Windows 10/11 x64 使用的本地托盘程序。它每 2 秒检查一次代理状态。检测到代理时，它会请求当前会话的 OneDrive 同步客户端正常退出。检测过程不访问外部网站，不下载 PAC 脚本，也不更改代理配置。

## 日常使用

- 双击 `OneDriveGuard.exe` 打开状态窗口。已有实例时会显示现有窗口，最多需要等 2 秒。也可以双击任务栏通知区域中的守护图标。
- 想先看检测结果，可以双击「仅检查状态.cmd」。它只显示这次检查的结果，不会启动守护或改变现有守护的行为。
- 关闭窗口会隐藏到托盘。点「退出守护」会停止监测，保留登录自启设置和 OneDrive 当时的开关状态。
- 需要临时同步时，先关闭系统代理、PAC 和 TUN。若代理仍开启，可先退出守护再手动打开 OneDrive，此时同步可能消耗代理流量。

## 触发和恢复

| 检测结果 | 程序行为 |
| --- | --- |
| Windows 默认连接开启手动代理或 PAC | 请求 OneDrive 正常退出。即使 PAC 对部分域名使用直连，也会触发。 |
| xray_tun、singbox_tun、Mihomo、Meta 或描述含 Wintun 的网卡处于 Up 状态 | 同样触发。状态为 Unknown 时，只有分配了非回环单播地址才触发。其他使用 Wintun 的 VPN 也可能触发。 |
| 仅运行 v2rayN、仅开启 Windows 的「自动检测设置」 | 不触发。 |
| 代理仍在且 OneDrive 被重新启动 | 再次请求退出。若 10 秒后仍未退出，则显示警告并重试，不强制终止进程。 |
| 所有代理信号消失，连续 30 秒检测正常 | 默认仅恢复本次守护运行期间由它请求关闭且确认退出的 OneDrive。原本关闭的客户端保持关闭。 |
| 检测失败、代理再次出现或两次检查相隔超过 5 秒 | 重置恢复倒计时。若有明确代理信号，仍然请求退出。 |

取消勾选自动恢复、退出守护或重启电脑都会清除本次恢复记录。若需要，可在代理关闭后从开始菜单手动启动 OneDrive。守护程序不更改 OneDrive 自身的登录启动选项。

## 流量和同步范围

这是按代理设置控制同步的工具。轮询、登录启动顺序和 OneDrive 正常退出需要时间，其间可能产生少量流量。它不判断具体请求是否经过代理，不检测单独设置的 WinHTTP、环境变量、浏览器代理或其他未列出的透明代理。它也不限制浏览器、Office 等其他应用的网络访问。

OneDrive 退出期间，本地文件的修改要等同步恢复后才能上传。仅联机文件可能暂时打不开。程序不会取消账号关联、重置 OneDrive 或删除同步文件。

## 安装位置与停用

启用「登录 Windows 时自动在后台运行」后，程序将可执行文件复制到当前用户的本地目录。这样即使 OneDrive 没有运行，也能在下次登录时启动守护。

- 本机程序和日志位于 `%LOCALAPPDATA%\OneDriveProxyGuard\`。日志文件为 `guard.log`，约 256 KiB 后轮换，保留一份旧日志。
- 当前用户的登录项为 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `OneDriveProxyGuard`，启动参数为 `--hidden`。
- 要停用，先取消勾选登录自启，再点「退出守护」。要卸载，完成停用后删除上面的本机程序目录。如需继续同步，手动启动 OneDrive 即可。

## 验证和构建

在本项目目录打开 PowerShell。第一条命令使用 Windows 自带的 .NET Framework 4.x 编译器运行模拟测试并构建程序。第二条命令只读检查当前环境。

```powershell
.\build.ps1
.\OneDriveGuard.exe --check | Out-String
```

构建只会更新项目目录里的 EXE。要替换已安装版本，先取消自启并退出旧版，再运行新版本并重新勾选自启。

检测实现使用微软文档描述的 [WinINet 连接标志](https://learn.microsoft.com/en-us/windows/win32/api/wininet/ns-wininet-internet_per_conn_optiona)。退出和恢复使用 [Microsoft Q&A 中列出的 OneDrive 命令行参数](https://learn.microsoft.com/en-us/answers/questions/4146363/how-to-close-batch-file-cmd-command-automatically) `/shutdown` 和 `/background`。若客户端版本或安装位置发生变化，可用只读检查和日志核对效果。
