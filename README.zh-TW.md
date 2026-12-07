<div align="right">

[English](README.md) | **[繁體中文](README.zh-TW.md)**

</div>

<div align="center">

# RimAgent

<img src="About/Preview.png" alt="RimAgent 預覽" width="640">

**以自然語言管理你的 RimWorld 殖民地。**

專為 RimWorld 1.7 設計的遊戲內 AI 助手。透過 86 項工具，以自然語言查詢殖民地、下達命令，並自行選擇操作前的把關方式。

**RimWorld 1.7** &nbsp;·&nbsp; **86 項工具** &nbsp;·&nbsp; **主動照顧** &nbsp;·&nbsp; **支援 MCP 擴充**

[![RimWorld 1.7](https://img.shields.io/badge/RimWorld-1.7-10b981.svg?style=flat)](#先決條件)
[![RimLLM Framework](https://img.shields.io/badge/RimLLM_Framework-%E2%89%A5_2026.11.24.2-38bdf8.svg?style=flat)](https://github.com/mushroomTW/RimLLM-Framework)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4.svg?style=flat)](#建置)

</div>

---

**快速跳轉：** [快速上手](#快速上手) · [執行模式](#模式與安全機制) · [決策模型](#決策模型選用) · [自主營運](#自主營運-autonomous-mode) · [工具清單](#工具功能清單) · [建置與測試](#建置)

---

## 快速上手

### 先決條件

- **RimWorld 1.7**
- **[RimLLM Framework](https://github.com/mushroomTW/RimLLM-Framework)**（版本需求 **2026.11.24.2 或更高**，以支援原生工具呼叫與決策模型）
- **模組載入順序：** `RimAgent` 必須排列於 `RimLLM Framework` **之後**載入。

> [!IMPORTANT]
> 所有底層大型語言模型（LLM）連線配置（API 供應商、金鑰、模型挑選、備援鏈與 Token 預算）皆在 **RimLLM Framework** 模組設定中管理。RimAgent 專注於提供殖民地操作工具與類別權限開關。

### 入門步驟

1. 安裝並啟用 **RimLLM Framework** 與 **RimAgent**，確保 RimAgent 排在框架之後載入。
2. 前往 **模組設定 > RimLLM Framework**，配置支援的模型供應商與連線憑證。
3. 載入存檔或開新遊戲，點擊底部導覽列上的精簡 **Agent** 圖示開啟助手視窗。初次使用建議選擇 **確認** 模式，可在每次命令執行前預覽具體動作。
4. 輸入指令（例如「殖民地現在狀況如何？」、「把 Alice 的就醫優先度設為 1」或「徵召所有人並移動到 (25, 30)」），按下 **發送** 或 Enter。

助手會先透過工具查詢目前地圖現況，再執行模式授權的操作。在確認模式下，請檢查預覽內容無誤後再行批准。

---

## 視窗介面與斜線指令

<p align="center"><img src="Documentation/images/window.png" alt="RimAgent 視窗" width="560"></p>

遊戲中點底部導覽列的 **Agent** 按鈕開啟。主選單則點右下角的頭像，可以列出與讀取存檔、搜尋網路、使用全域記憶。輸入框下方的下拉選單可切換模式、模型與推理強度。

在輸入框打 `/` 叫出指令選單：

| 指令 | 用途 |
| --- | --- |
| `/goal <內容>` | 排入長期目標；只打 `/goal` 會列出目標佇列 |
| `/compact` | 摘要較舊的對話，騰出上下文空間 |
| `/clear` | 清空對話 |
| `/stop` | 停止目前的指令 |

想加入自己的技能、子代理或 MCP 伺服器，請見 [技能設定](AgentPack/Skills/README.md)、[子代理設定](AgentPack/SubAgents/README.md) 與 [MCP 設定](AgentPack/MCP/README.md)。

---

## 模式與安全機制

透過單一執行模式設定，即可明確規範助手自行操作的授權界線：

| 模式 | 行為說明 |
| --- | --- |
| **確認** (Confirm) | 查詢類工具直接執行；任何變更遊戲狀態的命令均會生成預覽，等待玩家審核批准。 |
| **執行** (Execute) | 日常與常規命令直接執行，重大操作（如手術、交易、商隊等）須經玩家確認。主動照顧的重大操作由專屬設定獨立控管。 |
| **自動** (Auto) | 每次命令執行前，由次級模型或決策模型自動評估操作風險與「是否符合玩家指令意圖」。僅放行低風險且符合意圖的操作；高風險、未經請求或無法明確判定的操作一律附帶原因直接拒絕，**不會產生確認彈窗**。分類器模型與推理強度可在模組設定的「模型分工」中自訂。 |
| **完整權限** (Full access) | 所有已啟用的工具（含 MCP）直接放行執行，不受執行模式審核限制；但工具類別本身的開關仍受約束。 |

### 確認流程細節

- **確認與捨棄（Confirm / Discard）：** 點擊「確認」時，系統會直接執行預覽時捕獲的原始工具呼叫與參數，絕不重新向模型重複詢問，避免因重新採樣導致安全操作被重複執行或失真。點擊「捨棄」或送出新指令則會立即清空待審核佇列。
- **失敗連鎖保護：** 若已確認的多個命令中某一項執行失敗，後續待辦命令會保持暫停並等待玩家再次確認。失敗的命令因可能已部分變更遊戲狀態，會自佇列中移除；對話記錄會清楚標示已成功執行的命令數與剩餘待辦數。
- **本局不再詢問（Always allow）：** 在確認模式下，玩家可對符合條件的特定工具勾選記住授權（依工具名稱）。此授權僅留存於當前遊戲執行階段，執行 `/clear` 或重啟遊戲後即重設歸零，絕不寫入存檔。該選項絕不適用於 `mcp_call_tool` 或泛用選項按鈕（`use_gizmo`、`use_right_click_option`、`choose_option`）。
- **MCP 呼叫審查：** 確認與執行模式下，所有 MCP 工具呼叫均需玩家手動審核；自動模式下由分類器進行安全性評估；完整權限模式下直接執行已啟用的 MCP 工具。執行模式下的主動照顧則遵循重大操作確認開關。

> [!WARNING]
> 戰鬥指令受限於 LLM 往返推論延遲，通常存在數秒的時間差。因此戰鬥工具定位於宏觀的戰略集結、防線部署與戰術撤退，不適合用於毫秒必爭的即時戰術微操。

> [!CAUTION]
> 本機 MCP 伺服器係以當前作業系統使用者的身分與完整權限在背景執行處理序。請務必僅新增並啟用你完全信任的本機 MCP 伺服器。

---

## 決策模型（選用）

在 **RimLLM Framework 的 Decision 分頁**中配置專用決策模型後，RimAgent 會將其運用於高頻、低延遲的結構化評判場景。這類任務的可能選項固定且無需生成長文本，因此比通用對話模型更便宜、反應更迅捷：

- **自動模式風險判定：** 代替原本每步呼叫通用對話模型進行安全分類的做法，改由決策模型快速評判「該操作是否易於復原」與「是否為玩家明確要求」。評判依據內建於模組中。
- **長期目標完成審計：** 當 Agent 宣告 `/goal` 已達成時，決策模型會獨立進行客觀核對：是否所有步驟均已落實、是否仍有 Agent 可自主處理的遺漏、或是否遭遇必須由玩家介入的外部障礙。未通過審計的目標不會被草率移除，而是維持執行並要求 Agent 提供進一步驗證證據。
- **思考強度自動分流：** 在 Agent 視窗的模型下拉選單中選取「自動」後，決策模型會依指令與最近幾回合對話，替每句玩家指令挑選思考強度（off、low、medium、high）。把握低於模組設定中的最小信心門檻時，改用備援思考強度；「好」「繼續」這類很短的延續句直接沿用上一句的強度，不再詢問。

> [!NOTE]
> 若未設定決策模型，上述功能維持停用，助手行為與傳統機制完全一致。若已配置但呼叫時遭遇異常（如連線逾時、金鑰遺失、服務離線等），系統會自動平滑降級改用標準模型呼叫，絕不中斷指令處理流程。若需完全停用，只需在框架的 Decision 分頁中將供應商設回 Disabled 即可。

---

## 自主營運 (Autonomous Mode)

在模組設定中開啟 **主動照顧**，助手即可在背景根據突發事件與定時排程主動管理殖民地，並嚴格遵循當前選定的執行模式。在執行模式下，主動照顧的重大操作預設直接執行，玩家亦可在設定中啟用重大操作確認；完整權限模式下一律放行已啟用工具；確認模式則維持所有命令均需確認。

重大操作依各工具的固定風險等級標記（涵蓋交易、手術、泛用控制元件點擊與 MCP 呼叫等），不由模型動態降級。

- **應急事件響應：** 即時監控並回應襲擊爆發或結束、瀕臨精神崩潰危機、嚴重缺糧危機、殖民者倒地或失血過多，以及火災肆虐。遊戲內的抉擇信件與彈出對話框每 2 秒（現實時間）檢測一次；即使對話框暫停遊戲也會主動觸發，每個抉擇只觸發處理一次。
- **遊戲警報：** 預設開啟。助手會回應遊戲右下角的警報，包含其他模組新增的警報。紅色警報立即叫醒助手；其他警報先由決策模型判斷，無害或已在處理的就先略過。
- **指數退避重試機制：** 若異常狀況持續未能化解，系統會採取指數退避重試（先等待 1 遊戲小時，後續 2 小時），最多重試三次。若仍無法排除，Agent 會在對話框中正式回報放棄處置，待情況好轉後方才重置追蹤狀態；具備完善的狀態追蹤能力，避免過去單次觸發後即忽略持續災情的弊端。透過視窗停止按鈕或 `/stop` 中斷的任務，在危機解除前同樣不會反覆重試；中斷的定時巡檢則等待一個完整週期後再度啟動。
- **週期定時巡檢：** 每隔 6 個遊戲小時，助手會對全殖民地展開全面檢視，評估並規劃後續營運方針。
- **行動預算與冷卻控制：** 除完整權限模式外，每輪主動照顧設有 20 次工具呼叫上限。模組設定亦提供 0～60 分鐘的冷卻時間微調（預設為 0 分鐘關閉）。
- **持續目標 `/goal`：** `/goal` 具備完全獨立的推進生命週期，在任何模式下均遵循該模式的授權規則。單一目標文本上限為 4,000 字元，超出長度會明確拒絕而非直接截斷。目標狀態、階段性進展與完成紀錄皆隨存檔妥善保存。目標在判定達成前，必須在最後一項變更後發起查詢工具核實。若連續三輪面臨相同阻礙、連續三輪無有效工具行動、連續出錯或單次執行累計達 60 輪時，目標將自動掛起暫停，可透過 `/goal resume` 隨時喚醒重新推進；手動暫停狀態絕不會因編輯內容而被非預期重置。

---

## Agent 互通（A2A）

RimAgent 可以當作 [A2A](https://a2a-protocol.org/) 伺服器，讓其他 AI agent 下指令給它並讀取回覆。

- **開啟方式：** 在模組設定中開啟「A2A 伺服器」，關閉設定視窗後啟動。預設關閉。
- **連線位置：** Agent 卡片在 `http://localhost:47120/.well-known/agent-card.json`，JSON-RPC 在 `http://localhost:47120/a2a`，gRPC 用下一個連接埠 `47121`。連接埠可在模組設定中修改。
- **僅限本機：** 伺服器只接受這台電腦的連線，`Host` 標頭不是本機的請求會被拒絕。
- **與玩家同樣的規則：** 遠端指令照你目前的權限與執行模式執行。確認模式下，會改動遊戲的指令要等你在遊戲中確認。
- **耗時的指令：** 一句指令可能要跑好幾分鐘遊戲時間。送出時加上 `returnImmediately`，再用 `GetTask` 查詢進度；`CancelTask` 可以中止。

---

## 工具功能清單

16 大類別工具在預設「推薦」方案下除 MCP 外全面啟用。玩家可在模組設定中個別開關，或透過權限預設方案一鍵切換；當前所選模式決定各工具命令的執行流程。

| 類別 | 功能範例 |
| --- | --- |
| **觀察** (Observe) | 殖民地狀態、全域資源、外在威脅、科技研發、地圖環境、物件搜尋、遊戲百科（任何物品、建築、地板、研究與傷病，含模組內容）、允許區域、全圖摘要（地貌、房間、區域、礦脈、水域）、附座標格線的離屏俯視地圖、即時螢幕截圖、技能全文檢索、待處理抉擇與任務（檢視、接受、拒絕） |
| **工作** (Work) | 個人與批次工作優先度微調、每日作息時間表排定（狀態列的「復原」按鈕可一鍵復原） |
| **建造** (Build) | 採礦、伐木、收割、狩獵、拆除與搬運標記；藍圖規劃（單點、畫線、矩形填滿或邊框；單次最多 400 格）；物品互動禁用；點擊控制元件按鈕（含目標指向型指令）與右鍵選單功能調用 |
| **戰鬥** (Combat) | 殖民者徵召、戰略移動、攻擊目標、傷員救援、俘虜敵兵、急救包紮、裝備剝除、裝備拾取穿戴與進入低溫休眠艙 |
| **交易** (Trade) | 軌道商船與來訪貿易隊伍互動、買賣交易結算、商隊組建規劃（選配馱獸、行軍口糧與攜帶物資，集結階段隨時取消）、大世界地圖調度（世界物件與地塊探查、派遣商隊前往並指定抵達指令、行軍暫停與定居紮營） |
| **醫療** (Medical) | 殖民者健康狀況體檢、用藥等級規範、排定外科手術方案 |
| **囚犯** (Prisoner) | 囚犯生理心理狀態、互動與管教方針切換、無條件釋放 |
| **動物** (Animal) | 家畜與野獸清單、指派馴化、技能訓練、活動區域劃分 |
| **區域** (Zone) | 儲存區與冷藏庫規劃、種植區作物指定、儲存物資過濾條件調整 |
| **生產** (Production) | 生產加工工作台管理、清單帳單新增與排程微調 |
| **時間** (Time) | 遊戲暫停、速度倍率切換（1x、2x、3x、4x）、精準等待指定遊戲時間推進 |
| **MCP** | 動態載入並調用外部配置的本機 MCP 伺服器工具 |
| **網路** (Web) | `web_search` 與 `web_fetch` 預設透過 Parallel Search MCP 匿名服務搜尋外網資料與讀取指定網址；搜尋亦支援連接私有 SearXNG 伺服器 |
| **記憶** (Memory) | `file_memory_*` 系列工具支援讀取、列出、搜尋、建立、編輯與刪除記憶檔案；檔名以 `global_` 開頭者跨存檔共用，其餘專屬於當前單一存檔（兩範圍各上限 30 份檔案） |
| **子代理** (Subagents) | `delegate_task` 將獨立任務分配給 `AgentPack/SubAgents/` 目錄下具操作權限的子代理；唯讀子代理改用 Agent Framework 的 `background_agents_*` 背景工具 |
| **存檔** (Save) | 遊戲檢查點建立；在殖民者不幸罹難時自動評估讀回本局檢查點或自動存檔 |

### 重點子系統說明

#### 網路搜尋 (Web Search)

`web_search` 與 `web_fetch` 預設直接對接 [Parallel Search MCP](https://docs.parallel.ai/integrations/mcp/search-mcp) 匿名免費端點，無需配置 API 金鑰或架設伺服器。若偏好本地搜尋方案，可在模組設定中勾選「改用本機 SearXNG」並設定端點 URL（預設 `http://127.0.0.1:8888`，須支援 JSON 輸出，可參考 [free-web-search](https://github.com/vksco/free-web-search) 搭建）。本地模式會自動聚合 Google、DuckDuckGo 與 Qwant 並排除 Bing 雜訊。由於網路請求會外傳至外部服務，一律遵循當前模式的指令放行規則。

#### 檢查點與自動讀檔 (Save & Checkpoint)

存檔類別啟用時，若地圖上無敵對威脅、無傷倒地殖民者且無火災，RimAgent 每個遊戲日會自動產生一份安全檢查點（命名格式：`RimAgent-<殖民地>-<tick>`），常態保留最新 5 份。`list_saves` 可列出當前殖民地的所有檢查點與自動存檔（透過存檔內寫入的殖民地唯一識別碼自動匹配）。在開啟主動照顧的狀態下，一旦殖民者陣亡，系統會觸發評估任務，由 Agent 綜合研判是否呼叫 `load_save` 讀回安全紀錄，並將陣亡教訓總結為提示詞注入重開局的上下文中。每份存檔最多允許讀回 3 次；次數耗盡後該存檔與更早的歷史存檔將全面鎖定，強制接受損失；讀取舊存檔時會一併清除較新的檢查點。注意：無悔模式（Commitment Mode）不支援任何讀存檔干預。

#### 雙層記憶架構 (Memory System)

記憶系統基於 Agent Framework 的 `FileMemoryProvider` 構建，透過檔名前綴自動劃分儲存範疇：

- **全域記憶（Global Scope）：** 檔名以 `global_` 開頭者，統一儲存於模組資料目錄下的 `Memory/global-memory.json`。所有存檔共享同一份全域記憶，非常適合存放玩家個人的遊戲偏好與核心遊玩準則（慣例維護於 `global_preferences.md`）。
- **局內記憶（Save Scope）：** 其餘檔案皆為局內記憶，直接序列化於 RimWorld 遊戲存檔內部。新遊戲開局自動清空，讀取舊存檔時自動同步回溯至該時間點。
- **索引與規格：** 每次發送對話時，系統會自動將雙層範圍內所有檔案的名稱與摘要整合成一份索引注入上下文，Agent 僅在需要特定記憶時才調用工具讀取全文。各範疇容量上限為 30 份檔案，每份檔案容量上限為 4,000 字元；檔名限制 60 字元以內，描述資訊則壓縮為最多 200 字元的單行文字。

#### 子代理協同機制 (Subagents)

子代理架構參考 hermes-agent 的 `delegate_task` 模式。每個子代理定義於 `AgentPack/SubAgents/<名稱>/AGENT.md`，並透過 YAML Frontmatter 宣告可存取的工具類別、`read_only` 唯讀屬性及選用的 `reasoning` 推理強度。
Agent 單次可指派最多四項獨立任務說明；每項任務均在全新的獨立上下文環境中執行，由子代理專屬的提示詞、工具與模型進行運算，最終僅將彙整結果報告回傳給主 Agent。具操作權限的子代理透過 `delegate_task` 循序執行；唯讀型子代理交由 Agent Framework 的 `BackgroundAgentsProvider` 在背景執行，主 Agent 不必等待，且背景任務未完成前這句指令不會結束（指令結束時仍在跑的任務會被取消）。子代理僅能取用主設定已放行的工具類別，其下達的所有操作命令同樣受當前執行模式、確認機制、主動照顧配額、復原堆疊與執行復盤日誌完整約束。預設附帶的 `explore` 為涵蓋所有可查詢殖民地類別的唯讀查詢子代理。

---

## 運作架構

```text
玩家指令 → ColonyAgentSession → RimLLM Framework 模型 → 殖民地工具 → IGameWorld → RimWorld
```

模型取得的可用工具清單由當前執行模式與類別權限即時篩選決定；啟用子代理類別時，注入 `delegate_task` 以透過獨立模型呼叫協同運作。專案採用兩大抽象介面，確保核心邏輯無需啟動 RimWorld 即可進行高覆蓋率自動化測試：

- **`IChatClient`：** 支援在測試中使用預錄或腳本化模型回應，完全免除外部網路呼叫。
- **`IGameWorld`：** 支援在單元測試中建構記憶體虛擬遊戲世界；在正式遊戲環境中則由 `RimWorldGameWorld` 轉接至實際 RimWorld 引擎內部。

全介面文字與 Agent 主入口按鈕均提供英文、繁體中文及簡體中文的在地化支援。

---

## 建置

```bash
dotnet build "Source/RimAgent/RimAgent.csproj" -c Release
```

Release 建置會將產物輸出至 `Assemblies/RimAgent.dll`，並一併複製隨附的 SmashTools 與未隨框架打包的第三方必要依賴組件：

- **隨附 SmashTools 組件：** `SmashTools.dll`、`CoreLib.dll`。
- **Agent Framework 與 MCP SDK 組件：** `Microsoft.Agents.AI`、`Microsoft.Agents.AI.Abstractions`、`Microsoft.Extensions.AI.Evaluation`、`Microsoft.Extensions.Compliance.Abstractions`、`Microsoft.Extensions.VectorData.Abstractions`、`Microsoft.Extensions.FileSystemGlobbing`、`ModelContextProtocol.Core`。

RimWorld 1.7 原生具備 `System.Collections.Immutable`、`Microsoft.Bcl.Memory` 與 `Microsoft.Extensions.ObjectPool`，`HashCode` 則由 .NET 10 執行階段原生提供。RimWorld 在遊戲啟動時會透過 `Assembly.GetTypes()` 與 `GetFields()` 掃描所有組件，因此所有基底型別與欄位依賴均能完美解析。本專案預設透過相對路徑 `../RimLLM Framework/Assemblies` 引用框架組件（非預設目錄時可透過建置參數 `/p:RimLLMDir=<路徑>` 自訂覆寫）。

---

## 測試

### 單元測試（離線）

```bash
dotnet test "Source/RimAgent.Tests/RimAgent.Tests.csproj"
```

NUnit 測試套件執行於 .NET 10 環境，無需啟動 RimWorld 即可瞬間執行，完整覆蓋工具行為、命令預覽閘門、存讀檔狀態復原、風險安全分類，以及本手冊所載之工具數量一致性校驗。

### 遊戲內整合測試

遊戲內整合測試專案位於 `Source/RimAgent.InGameTests/`，基於 SmashPhil DevTools 開發，建置輸出至專屬的開發測試伴隨模組 `Source/RimAgent.InGameTests/Mod/Assemblies/`，不隨正式版本向玩家散布。

1. 執行 `dotnet build Source/RimAgent.slnx -c Release` 建置全部專案。
2. 將測試伴隨模組連同 RimAgent 及前置模組一同載入。
3. 透過 DevTools Test Explorer 圖形介面執行，或以命令列引數 `--pid GreenMushroom.RimAgent.InGameTests --test --where "namespace =~ RimAgent.InGameTests" --exit` 啟動遊戲自動執行。
4. 測試套件會實際建立殖民地並切換遊戲場景，測試前請務必存檔。測試日誌將產出至遊戲資料目錄下的 `Test.log` 與 `test-report.md`；亦可在 `Mod/Configs/UnitTestConfig.xml` 指定自訂輸出目錄。整合測試完整涵蓋生命週期啟動、殖民地各類實體操作、SmashTools 引擎初始化與跨執行緒派發。基於標記檔啟用的真模型實測獨立於常規測試，需另行配置金鑰。

第三方依賴來源版本均固化記錄於 `Source/Libs/`。使用 PowerShell 7 執行 `pwsh -File Source/Build-Dependencies.ps1` 可自動重建依賴組件；該腳本會將原始碼暫存於 `.scratch/` 並校驗輸出二進位檔案之 SHA-256 雜湊值。完整散布授權聲明請參閱 `ThirdPartyNotices.txt`。

---

## 授權條款

本專案依據 [MIT License](LICENSE) 條款開放原始碼。
