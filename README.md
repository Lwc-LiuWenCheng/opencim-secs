# OpenCIM.SECS

OpenCIM 项目的 SECS/HSMS 公共基础库。本仓库独立构建、独立版本、独立发布，只放可复用的核心契约、SML/E5 编解码和 HSMS 连接器；不包含任何 EAP 私有业务契约或设备模拟器。

## 组成

| 目录 | NuGet 包 | 职责 |
|---|---|---|
| `src/OpenCIM.SECS.Contracts` | `OpenCIM.SECS.Contracts` | SECS 消息/帧/Item 模型、HSMS 控制消息、JSON 契约、`secs.proto` 生成的消息 |
| `src/OpenCIM.SECS.Parser` | `OpenCIM.SECS.Parser` | SML 解析/渲染、E5 Item 编解码、嵌入式解析器 |
| `src/OpenCIM.SECS.Connector` | `OpenCIM.SECS.Connector` | HSMS 连接器：帧切分、状态机、Select、设备号校验、事件与重连 |

包 ID 按产品名 `OpenCIM.SECS.*` 命名，C# 命名空间按 .NET 惯例为 `OpenCim.Secs.*`。跨仓库只能通过 NuGet 包引用，不引用其他仓库的源码。

## 构建与测试

需要 .NET SDK 10.0.403（见 `global.json`）。

```bash
dotnet restore
dotnet build --no-restore -warnaserror
dotnet test
dotnet pack -c Release -o artifacts
```

`secs.proto` 是公共 wire 契约的唯一来源；包内 `protos/secs.proto` 供下游仓库在私有 proto 中 `import "secs.proto";` 使用。下游添加对 `OpenCIM.SECS.Contracts` 的引用时设置 `GeneratePathProperty="true"`，在自身 proto 项上通过 `AdditionalImportDirs="$(PkgOpenCIM_SECS_Contracts)/protos"` 引入，不要复制或重新生成公共契约类型。

## 版本与发布

- 版本由标签 `vX.Y.Z` 决定（工作流把 `VersionPrefix` 覆盖为标签版本）；默认开发版本为 `0.1.0`。
- `v*` 标签触发 NuGet 打包、测试和推送；推送使用 NuGet Trusted Publishing（GitHub Actions OIDC）换取临时 API Key，不使用长期 API Key。
- 三个库均标记 `IsAotCompatible`，由 AOT 分析器检查；可执行程序的 Native AOT 由各自仓库负责。

首次发布前，需要在 nuget.org 的 [Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) 页面添加策略：Policy Owner 选择拥有这些包的个人账号或组织，Repository Owner 填 GitHub 账号 `Lwc-LiuWenCheng`，Repository 填 `opencim-secs`，Workflow File 填 `release.yml`（只填文件名），Environment 留空（工作流未使用 environment）。如果策略要求选择 Scope，需要覆盖三个包的新包发布和新版本发布。随后在 GitHub 仓库的 Actions Secrets 中配置 `NUGET_USER`，值为 nuget.org 用户名（不是邮箱）。仓库不需要也不应配置 `NUGET_API_KEY`。

[NuGet/login@v1](https://github.com/NuGet/login) 会用 GitHub OIDC 令牌向 nuget.org 换取有效期 1 小时的临时 API Key；工作流在构建、测试和打包完成后才登录，确保临时 Key 在推送时仍然有效。

## CI/CD

- `.github/workflows/ci.yml`：push / PR / 手动触发，在 Ubuntu 与 Windows 上 `-warnaserror` 构建并运行全部测试，Linux 侧另产出 NuGet 包 artifact。
- `.github/workflows/release.yml`：仅 `v*` 标签触发；校验版本号、重新构建并测试、打包三个包，再通过 `NuGet/login@v1` 用 OIDC 换取临时 API Key 推送到 nuget.org（`--skip-duplicate`）；发布成功后自动创建 GitHub Release 页面（标题 `OpenCIM.SECS <tag>`）。标签版本必须与准备发布的版本一致。
- 已发布的 `v0.1.0` Release 页面：<https://github.com/Lwc-LiuWenCheng/opencim-secs/releases/tag/v0.1.0>。
- 工作流使用 .NET 10 SDK（`global.json` 要求 `10.0.403`，`rollForward: latestFeature`）；NuGet 包元数据使用 `PackageLicenseFile` 携带 MITNC-1.1 LICENSE。

## 许可

本项目采用 **MIT + No Capture License (MITNC-1.1)**。这是 **source-available** 许可，不是 OSI 开源许可；完整条款见 [LICENSE](LICENSE)，采用时不得删除或改写许可条款。NuGet 包使用 `PackageLicenseFile` 携带 LICENSE，不使用 `PackageLicenseExpression=MIT`。
