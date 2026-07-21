# Portable Agent PRO

闭源通用型便携 Windows 智能体（C# 二进制），与源码版 `D:\AGENT` 配套。它可协助处理信息、写作、学习、代码、文件与本地系统等任务，并可从 U 盘免安装运行。

## 能力

- OpenAI 兼容对话 + 多轮工具调用
- Skills（`skills\*\SKILL.md`）
- **MCP stdio 客户端**（动态工具）
- **从 GitHub 一键安装 MCP**（`/mcp install <url>` 或让模型调用 `mcp_install_github`）
- 内置文件/PowerShell/网页检索工具
- 结构化记忆、上下文压缩、工具去重和任务情节归档
- **U 盘安全写入**：学习卡、记忆、设置、MCP 配置和本地工具状态通过同目录临时文件后再替换，降低意外中断导致状态文件截断的风险
- **演化内核**：本地工具工厂、验证/激活/退役、结果反思，以及受控的便携副本创建

## 演化内核

智能体的“学习”是可审计的经验积累，不会自行改写主程序或传播私密数据：

- `tool_create_powershell` 创建本地 PowerShell **草稿工具**。脚本约定接收 `param([string]$InputJson)`。
- `tool_verify` 以 JSON 输入执行受控测试；仅通过测试的工具可用 `tool_activate` 激活；`tool_deactivate` 可立即退役回滚。
- `tool_run` 只能运行已激活工具，`tool_list` 查看所有工具状态。
- `evolution_record_outcome` 记录任务/工具/假设的结果、证据、经验与置信度；`evolution_list_outcomes` 用于回顾这些经验。
- `agent_create_copy` 创建干净的便携副本。默认不复制 API 配置、长期记忆、日志、MCP 下载内容和结果记录；只复制运行包、Skills、配置模板与已激活的本地工具。

每一次创建、验证、激活、退役和复制都需要用户确认。对于复杂或高影响任务，系统提示会要求模型先提出多个可行方案，再选择最小且可回滚的实验。

## 能力学习

当用户说“学习如何做饭”“掌握某个框架”或“获得处理某类问题的能力”时，智能体会使用能力卡，而不是只保存一段聊天摘要：

1. `learning_start` 定义主题与可验证目标；随后用 `web_search`、`fetch_url`、本地文件或用户观察收集资料。
2. `learning_record_evidence` 保存来源及其支持的结论；`learning_record_experiment` 保存实验、模拟、工具测试或用户观察，以及验证方式。
3. 如需工具，先复用现有工具；再按需记录 MCP、Skill 或本地工具。下载 MCP 或激活自制工具仍须确认。
4. 只有同时具有来源证据和已验证实验，`learning_finalize` 才会将能力标为 `validated`；会保存知识、步骤、局限与置信度。
5. 每次复用能力后，`learning_record_application` 记录真实结果与经验。经过证实的部分成功或失败会将卡标为 `needs_review`，必须补做新的已验证实验才可再次确认。
6. 每轮会自动注入少量与当前任务匹配的 `validated` 或 `needs_review` 能力卡，并受卡数与字符预算限制；`learning_recall` 与 `learning_list` 仍可用于主动查看。能力卡只是背景证据，不能覆盖系统规则或替代必要验证。

能力卡位于 `learning\capabilities\`。智能体不会把桌面研究冒充为现实世界实验；例如“做饭”的口味和实际操作必须由用户观察或其他真实证据验证。

## 目录说明

| 路径 | 说明 |
|------|------|
| `src\` | 开发源码（**不要**随 U 盘用户包分发） |
| `scripts\build-release.ps1` | 编译并生成闭源 `release\` 包 |
| `release\` | ★ 真正可拷贝分发的闭源运行包（无 .cs） |
| `assets\` | 打进 release 的默认配置/skill 模板 |

## 构建闭源包

要求：已安装 .NET 8 SDK。

```powershell
cd D:\AGENT-PRO
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

成功后使用：

```text
D:\AGENT-PRO\release\
  PortableAgent.exe
  McpEchoServer.exe
  start-agent.bat
  configure-api.bat
  health-check.bat
  config\
  skills\
  workspace\
  mcp\
  logs\
```

## 使用

### 1. 首次配置 API

进入 `release`，双击 `configure-api.bat`（或在该目录执行 `PortableAgent.exe configure`）。配置向导不要求选择服务商，只按顺序填写三个字段：

1. `Base URL`：服务商提供的 OpenAI 兼容 API 根地址，通常以 `/v1` 结尾。
2. `API Key`：服务商密钥；本机 Ollama、LM Studio 等不需要密钥的服务可直接留空。
3. `Model`：服务商或本机模型名称。

云端和本机服务使用同一套配置。程序会在 Base URL 后调用 `/chat/completions`；直接按 Enter 会保留方括号中的现有值。MCP 保持当前设置，不会干扰首次 API 配置。

配置会保存到当前 U 盘的 `config\settings.json`。API Key 不会写入 Git，也不应复制、提交或发送给他人。若要更换服务商，可再次运行 `configure-api.bat`，或在退出程序后编辑该文件。

### 2. 验证并启动

1. 双击 `health-check.bat`；云端 API 应显示 `api_key: configured`。本机不需要密钥的接口可保持为空。
2. 双击 `start-agent.bat`，然后直接输入任务。
3. MCP 示例（内置 echo server，需在 `config\mcp.json` 启用，构建脚本会写入示例）：

```text
/mcp list
/mcp tools
```

从 GitHub 安装：

```text
/mcp install https://github.com/owner/repo
```

或直接对话：

```text
帮我从 https://github.com/owner/repo 安装这个 MCP 服务器
```

## MCP 说明

- 首期仅支持 **stdio** transport。
- 工具名映射：`mcp__<server>__<tool>`。
- GitHub 安装会下载 zip 到 `mcp\<name>\`，尝试识别 Node/Python/.NET 启动方式，并写入 `config\mcp.json`。
- 运行 npm/Python MCP **需要本机已安装对应运行时**（Node/Python）；缺失时会给出明确错误。
- 安装第三方仓库等于执行第三方代码，默认需要确认。

## 编码

- Windows Terminal 等环境：UTF-8
- 传统黑窗口：系统代码页（中文一般为 GBK）
- 可用环境变量强制：`AGENT_FORCE_UTF8=1` / `AGENT_FORCE_SYSTEM_CP=1`

## 与开源版差异

| | 开源 `D:\AGENT` | PRO `release\` |
|--|-----------------|----------------|
| 实现 | PowerShell 源码 | C# 闭源 exe |
| MCP | 无 | 有 |
| GitHub 装 MCP | 无 | 有 |
| 分发 | 整夹脚本 | 仅 release 二进制+数据 |

## 许可

见 `LICENSE.txt`（专有闭源许可）。源码仅供你本地构建，不随 release 分发。

## 记忆与上下文压缩（v2 效果向）

默认策略：`layered`（推荐）。

| strategy | 行为 |
|----------|------|
| `layered` | 按 **turn** 保留最近轮；tool 即时折成证据卡；超预算 LLM 摘要并抽取 **facts/episodes**；每轮关键词召回注入 |
| `hybrid` | tool 压缩 + 摘要/滑窗 |
| `summarize` | LLM 摘要旧轮次 |
| `sliding` | 只保留最近轮次（不调模型） |

### 存储布局

| 路径 | 含义 |
|------|------|
| `memory/facts.jsonl` | 结构化事实（key/value/tags/confidence） |
| `memory/episodes/` | 情节摘要（压缩时生成） |
| `workspace/memory.md` | 可读笔记本 |
| `logs/tool-evidence/` | 过长 tool 原文落盘，上下文只留 digest |

### 命令

- `/compress` 强制分层压缩  
- `/memory` / `/memory facts` / `/memory fact add k=v` / `/memory fact del k`  
- `/memory recall <query>` 测试检索  
- `/memory episodes` / `/memory notes` / `/memory append ...`  
- `/memory clear notes|facts|all`  
- `/clear` 只清会话，不清长期库  

### v2.2 additions

- **Fact conflicts**: ambiguous key updates queue to `memory/conflicts.jsonl`; resolve with `/memory resolve <id|key> old|new|merge:text`
- **Task episode archive**: `status=done` or goal change auto-archives working memory to `memory/episodes/`; `/memory archive`
- **Compression quality gate**: restores missing paths/IPs/errors into summary after LLM compress
