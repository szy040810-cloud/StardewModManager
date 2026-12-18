# 开发日志

## 2026-12-17 · 从存档列表到整合包

最初想为每个存档记住一份 Mod 列表。后来决定把列表做成可以命名、浏览和启动的整合包。这样开新档之前就能先搭配好模组。多个包共用游戏本体。

### 首版设计建议

- 主页列出整合包，点击名称查看内容，启动按钮直接使用选中包。存档关联可选，进入游戏后手动选档。
- 使用 [SMAPI 的启动参数](https://github.com/Pathoschild/SMAPI/blob/develop/src/SMAPI/Program.cs) `--mods-path` 指向包的独立目录。先复制完整安装包验证配置隔离，缺前置或重复 ID 时提示并暂停。退出后再切换。
- 模组别名与分类按 UniqueID 保存，保留原始清单。更新检查按来源去重，断网和限流需单独提示。自动下载安装尚未纳入范围。
- 参考 [JuniGrid](https://github.com/MLD-yu/JuniGrid) 的清单扫描、配置和限流设计，未引入其源码。根据 [Nexus SSO 示例](https://github.com/Nexus-Mods/sso-integration-demo)，正式接入需申请本项目的应用标识。

### 待验证

- [ ] 使用两个模拟目录测试模组清单、前置依赖和整合包切换。
- [ ] 检查两个包内同一模组的配置是否相互独立。
- [ ] 用测试环境完成 README 中的三次启动，核对实际加载记录。

Windows、C#、WPF 和 SQLite 是候选方案，尚未定案。
