# AGENT 指南

## 提交规范
- **不要**每次修改完就自动提交(`git commit`)。
- 只有当我(用户)**明确表示要提交**时,才执行提交。
- 在收到明确的提交指令之前:可以自由地修改代码、构建、测试、运行,但**不 commit、不 push**。
- 提交后如需推送(`git push`),同样需要我明确指示。

## 开发 / 发布(dev vs prod)
- **默认用 dev(Debug)进行开发、修改、编译、调试。** dev 使用独立数据库 `time-ledger-dev.db`,与正式数据隔离,可安全试验。
  - 编译运行 dev:`dotnet run --project src/TimeLedger.App`(或 `dotnet build -c Debug`)。
  - dev 库首次运行会自动从正式库(`time-ledger.db`)复制一份作为起点(见 `AppPaths.SeedDevDbIfNeeded`)。
- **只有当我明确指定时,才编译 / 运行 prod(Release)。** prod 用正式库 `time-ledger.db`,并通过 `tools/install.ps1` 打包安装、替换本机版本。
- **prod 发布前必须检查数据是否需要升级**:
  - 若新增/变更了数据库结构(表、列、索引等),要确认迁移逻辑存在且**幂等**(见 `Database.Migrate` 与 `SchemaSql` 里的 `IF NOT EXISTS`)。
  - 需要升级正式库数据时,必须**平滑升级**:保留既有数据、只做增量迁移(补表/补列/数据转换),不得清空或破坏用户已有统计。

