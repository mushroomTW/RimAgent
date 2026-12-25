# 功能地圖

從玩家的角度列出 RimAgent 的功能：怎麼操作到它、改動後用什麼證明它還正常。
使用者說「左下角那個」「確認那一步」時，用這張表對上功能名稱；驗證改動時，照「證明」欄跑。

- **單元測試**：`dotnet test Source/RimAgent.Tests`（離線，假世界 `FakeGameWorld`）。
- **遊戲內測試**：`Source/RimAgent.InGameTests`（DevTools）。跑法見 AGENTS.md「遊戲內測試」。
- **截圖存證**：介面改動一律截圖再 Read 檢查，純文字比對看不出版面問題。用 `AgentUiDriver`：`OpenAgentWindow()` → `CaptureProof("名稱")` → 存到 `<存檔資料夾>/RimAgentProof/名稱.png`。

## 對話視窗

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 開關視窗 | 遊戲內右上角／主選單右下角的浮動收合頭像（`Window_Agent.Collapsed.cs`），點開展開、按 `-` 收合 | `AgentUiDriverTests`（截圖 `agent-window.png`） |
| 主選單使用 | 主選單右下角的收合頭像，點開；帶主選單按鈕／子視窗操作、全部存檔的列出與讀取、全域記憶、網路搜尋、MCP、技能；進新局或無對話存檔時延續至單局遊戲 | `MainMenuSessionTests`；遊戲內 `MainMenuProof`（截圖 `main-menu-icon`、`main-menu-window`） |
| 視窗位置與大小記憶 | 拖曳標題列、右下角 | 截圖：關閉再開，位置不變 |
| 模式／推理強度／模型選單 | 輸入框底列的文字下拉（模式在左，模型與思考強度在右） | `AutoModeTests`、`DecisionRoutingTests`；遊戲內 `ComposerProof` 截圖 |
| 發送／停止 | 輸入框右側按鈕；處理中變成停止 | `ColonyAgentSessionTests` |
| 插話 | 處理中直接輸入送出 | `InterjectionTests` |
| 輸入 token 顯示 | 標題列；游標停留看歷史則數與壓縮門檻 | `ContextBreakdownTests` |
| 上下文面板（各部分 token、壓縮門檻） | 點標題列的用量條；`~` 為估算 | `ContextMeterTests`；遊戲內 `ContextPanelProof`（截圖、tokenizer 由框架出貨） |
| 對話流（氣泡、分隔線、工具摘要可展開） | 對話區；點工具摘要展開 | `ToolGroupTests`、`AgentTranscriptTests`；截圖 |
| Markdown、LaTeX 轉純文字 | 模型回覆 | `ReplyMarkdownTests`、`LatexMathTests` |
| 框選複製、右鍵複製工具列 | 拖曳選取；工具列按右鍵 | `TranscriptUiTests`（遊戲內）；截圖 |
| 思考鏈顯示 | 模型回覆含思考內容時 | 截圖 |
| 摘要與後續步驟 | 用過工具的回覆下方綠底卡片；點步驟填入輸入框；RimAgent 設定視窗「做事方式」，新會話生效 | `RunRecapTests`；遊戲內 `RecapProof`（截圖 `recap-card`） |
| 提示建議 | 玩家指令回覆後、沒有摘要卡片時，空輸入框顯示建議，按 Tab 採用；RimAgent 設定視窗「做事方式」 | `RunRecapTests`；遊戲內 `RecapProof`（截圖 `prompt-suggestion`） |
| 回覆風格、AGENTS.md 指示 | Agent 視窗導覽列齒輪開 RimAgent 設定視窗「指示與風格」；AGENTS.md 存在 `<存檔資料夾>/RimAgent/AGENTS.md`，所有存檔共用 | `ReplyStyleTests`、`PlayerNotesFileTests`；遊戲內 `AgentUiDriverTests.AgentSettingsWindowRenders`（截圖 `agent-settings-*`） |
| 截圖與貼上圖片 | 視窗內附圖、剪貼簿貼上 | `TranscriptScreenshotTests`、`DibDecoderTests`、`ImageAttachingTests` |
| 捲動跟隨、「回到最新」按鈕 | 對話區向上捲動 | 截圖 |
| 輸入歷史 | 輸入框焦點時按 ↑／↓ | 截圖 |
| 復原按鈕 | 輸入框底列；只在有可復原的操作時出現 | `AgentFixesTests`；截圖 |

## 斜線指令

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 指令補全選單 | 輸入框開頭打 `/`，↑／↓ 瀏覽，Tab／Enter 帶入 | `SlashCommandsTests`；截圖 |
| `/goal`（檢視、新增、draft、clear、pause、resume）與目標列（暫停／恢復、刪除、展開後編輯或刪除） | 輸入框；目標列在輸入框上方 | `GoalProgressTests`、`DecisionGoalAuditTests`、`SlashCommandsTests`；遊戲內 `ComposerProof` 截圖 |
| `/clear` | 輸入框 | `SlashCommandsTests` |
| `/compact` | 輸入框 | `CompactionTests` |
| `/stop` | 輸入框，或停止按鈕 | `ColonyAgentSessionTests` |

## 模式與確認

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 確認／執行／自動／完整權限 | 標題列模式選單 | `CommandGateTests`、`AutoModeTests` |
| 預覽確認與捨棄 | 變更遊戲狀態的工具呼叫後出現的預覽 | `CommandGateTests`；遊戲內 `PendingUiCheck`；截圖 |
| 失敗連鎖保護 | 已確認的多個命令中有一項失敗 | `CommandGateTests` |
| 失敗迴圈守衛 | 同一句裡同一個工具一再回同樣的錯誤 | `FailureLoopGuardTests` |
| 本局不再詢問 | 預覽上的勾選；MCP 與通用按鈕工具不提供 | `CommandGateTests`、`ToolGuardTests` |
| MCP 呼叫審查 | 啟用 MCP 伺服器後呼叫其工具 | `McpTests` |

## 自主營運與目標

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 主動照顧（事件響應、日常維護、定時巡檢） | RimAgent 設定視窗「自動看家」 | `AutonomousTests`、`AutonomousRunnerTests` |
| 指數退避重試 | 異常狀況持續未化解 | `AutonomousRunnerTests` |
| 行動預算與冷卻 | RimAgent 設定視窗「自動看家」 | `AutonomousTests` |
| 決策模型分流與目標審計 | 框架 Decision 分頁設定決策模型；模型選單選「自動」 | `DecisionTests`、`DecisionRoutingTests`、`SystemOneTests`；遊戲內 `SystemOneCheck` |
| 決策校準紀錄 | 開啟執行紀錄；模組設定「決策模型」分頁的「校準統計」 | `DecisionLedgerTests`；遊戲內 `AgentUiDriverTests.DecisionCalibrationRendersInSettings`（截圖 `decision-calibration`） |

## 工具與擴充

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 遊戲工具（觀察、工作、建造、戰鬥、交易、醫療、囚犯、動物、區域、生產、時間、存檔、世界、商隊、任務、飛船） | 模型呼叫；RimAgent 設定視窗「工具」頁可依類別開關 | `Tools/*Tests`；遊戲內 `MapWorldTests.*` |
| 戰鬥自動駕駛 | 主模型呼叫 `combat_autopilot`（需決策模型） | `CombatAutopilotTests`、`CommandGateTests`；遊戲內 `MapWorldTests.CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere` |
| 地圖截圖與總覽 | `view_map` 類工具 | `MapShotTests`、`MapOverviewToolsTests`；遊戲內 `MapViewCheck` |
| 房型藍圖 | `place_blueprint shape=layout` | `BuildToolsTests`；遊戲內 `LayoutCheck`、`ShipLayoutCheck`（截圖） |
| 腳本工具 `run_script` | 模型呼叫 | `ScriptToolsTests`；遊戲內 `VisionScriptCheck` |
| 知識庫 `wiki_search`／`wiki_read`（SAG2；自動收錄啟用模組的 Def 說明與研究／製作／生態區關聯、任務與事件文字、介面說明） | 自動；Wiki 與筆記在 `AgentPack/Knowledge/`、`<存檔資料夾>/RimAgent/Knowledge/`，模組內容第一次查詢時從遊戲讀取 | `ModKnowledgeTests`、`WikiBm25IndexTests`；遊戲內 `StartupTests.ActiveModContentIsIndexedForWikiSearch`（加載 Milira Race 時多驗實際內容）、`ModKnowledgeRelatesWildlifeToBiomes` |
| 技能 `load_skill`（AF AgentSkillsProvider） | `AgentPack/Skills/` | `AgentPackTests` |
| 子代理（寫入走 `delegate_task`；唯讀走 AF 背景代理，LoopAgent 等任務收尾） | `AgentPack/SubAgents/` | `SubagentTests` |
| 記憶 | 模型呼叫記憶工具 | `MemoryScopeTests`、`WebAndMemoryTests` |
| 網頁搜尋與擷取（`web_search`、`web_fetch`，SearXNG／Parallel MCP） | 模組設定 | `WebAndMemoryTests` |
| MCP 伺服器 | `AgentPack/MCP/servers.json` | `McpTests` |
| 執行紀錄 | 模組設定「記錄 Agent 運行過程」 | `RunLogTests`、`RunLogStatsTests` |
| A2A 伺服器（JSON-RPC、gRPC） | 模組設定進階「讓其他 AI agent 與 RimAgent 對話」；Agent 卡片在 `http://localhost:<埠>/.well-known/agent-card.json` | `A2AServerHostTests`；遊戲內：開啟後以 A2A 用戶端送 `SendMessage`（JSON-RPC 與 gRPC 各一次），任務應出現在對話視窗並以 `[A2A]` 標示 |
| 工具使用統計、常用工具包預載、失敗經驗 | 自動；統計存在 `<存檔資料夾>/RimAgent/tool-usage.json` | `ToolUsageStatsTests` |

## 載入與相容

| 功能 | 怎麼操作到 | 證明 |
| --- | --- | --- |
| 出貨組件都能載入、沒有重複的 MEAI | 啟動遊戲 | 建置期 `CheckShippingRules`；遊戲內 `StartupTests` |
| A2A/ 出貨組件剛好夠用、不與遊戲／框架重複 | 建置 `RimAgent.A2A`（Release） | `A2AShippingTests` |
| SmashTools 初始化與主執行緒派送 | 啟動遊戲 | 遊戲內 `SmashToolsTests` |
| 讀檔後狀態還原 | 讀取存檔 | 遊戲內 `ReloadCheck` |
| Unity 訊息方法會被呼叫 | — | `UnityMessageMethodTests` |
