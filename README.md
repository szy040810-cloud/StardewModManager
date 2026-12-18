# StardewModManager

星露谷物语模组管理器。玩家可以在同一份游戏上创建多个整合包，点击包名查看模组，点击「启动」加载该包。

当前可运行 Windows 定位原型，整合包管理仍在设计中。参见[开发日志](DEVELOPMENT.md)。

| 编号 | 需求 |
| --- | --- |
| F01 | 给不同存档准备具名整合包，查看内容并按包启动 |
| F02 | 自定义模组名称 |
| F03 | 自定义模组分类 |
| F04 | 发现线上新版本时提醒玩家 |
| F05 | 访问 Nexus Mods 并登录个人账号 |
| F06 | 自动定位游戏本体和 SMAPI，支持手动指定目录 |

## v0.1 接手入口

在 Windows 64 位项目目录运行 `powershell.exe -NoProfile -File .\build.ps1 -Test` 构建并测试，再运行 `.\bin\StardewModManager.exe`。输入编号选择，B 浏览，R 重新检测，Q 退出。输入 Y 确认后保存至 `%LOCALAPPDATA%\StardewModManager\game.txt`。详见[定位方案](DEVELOPMENT.md#f06)。

开发顺序为定位游戏本体 → 定位 SMAPI → 读取版本 → 扫描模组 → 创建和管理整合包 → 按包启动。

## 整合包启动验收

准备「休闲」和「联机」两个测试包，按休闲 → 联机 → 休闲启动。逐次对照 SMAPI 日志与整合包详情，确保只有选中的模组及必要前置被加载，原游戏 Mods 目录保持不变。
