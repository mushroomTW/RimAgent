using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using RimAgent.Agent;
using RimAgent.Mcp;
using RimAgent.Tools;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    internal enum AgentPage
    {
        Chat,
        Skills,
        Memory,
        Mcp
    }

    private const float PageHeaderHeight = 58f;
    private const float PageRowPad = 10f;
    private const float PageRowGap = 6f;
    private const float PageButtonHeight = 26f;

    private AgentPage _page = AgentPage.Chat;
    private Vector2 _pageScroll;
    private float _pageContentHeight;
    internal string? ExpandedItem { get; set; }
    private float _pageTitleWidth;
    private readonly Dictionary<string, string> _skillContent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Source, List<MarkdownBlock> Blocks)> _markdownCache = new(StringComparer.Ordinal);
    private (string Name, Task<string> Load)? _skillLoad;
    private Task<IReadOnlyList<McpServerListing>>? _mcpLoad;
    private IReadOnlyList<McpServerListing>? _mcpListing;
    private string? _mcpLoadError;
    private readonly Dictionary<AgentMemoryStore, IReadOnlyList<MemoryFileInfo>> _memoryFiles = [];
    private int _memoryFilesFrame = -1;

    internal AgentPage Page
    {
        get => _page;
        set
        {
            if (_page == value) return;
            _page = value;
            _pageScroll = Vector2.zero;
            _pageContentHeight = 0f;
            ExpandedItem = null;
        }
    }

    private void TogglePage(AgentPage page) => Page = Page == page ? AgentPage.Chat : page;

    /// <summary><paramref name="titleRight"/> 是右上角狀態膠囊的左緣，標題不能畫過去。</summary>
    private void DrawPage(Rect rect, RimAgentGameComponent component, float titleRight)
    {
        _pageTitleWidth = titleRight - rect.x;
        switch (Page)
        {
            case AgentPage.Skills:
                DrawSkillsPage(rect, component.Skills);
                break;
            case AgentPage.Memory:
                DrawMemoryPage(rect, component.Memory);
                break;
            case AgentPage.Mcp:
                DrawMcpPage(rect, component.Mcp);
                break;
        }
    }

    private float DrawPageHeader(Rect rect, string title, string description)
    {
        Text.Font = GameFont.Medium;
        GUI.color = TitleColor;
        Text.WordWrap = false;
        Widgets.Label(new Rect(rect.x, rect.y, _pageTitleWidth, 32f), title.Truncate(_pageTitleWidth));
        Text.WordWrap = true;
        Text.Font = GameFont.Small;
        GUI.color = MutedTextColor;
        float h = Text.CalcHeight(description, rect.width);
        Widgets.Label(new Rect(rect.x, rect.y + 34f, rect.width, h), description);
        GUI.color = Color.white;
        return Mathf.Max(PageHeaderHeight, 34f + h + 12f);
    }

    /// <summary>頁面內容用捲動區；回傳內容寬度，畫完要呼叫 EndPageScroll 記下高度。</summary>
    private float BeginPageScroll(Rect body)
    {
        var view = new Rect(0f, 0f, body.width - 16f, Mathf.Max(_pageContentHeight, body.height));
        Widgets.BeginScrollView(body, ref _pageScroll, view);
        return view.width;
    }

    private void EndPageScroll(float height)
    {
        Widgets.EndScrollView();
        _pageContentHeight = height;
    }

    private float DrawPageRow(float width, float y, string key, string title, string? subtitle, string? badge, out bool expanded)
    {
        expanded = ExpandedItem == key;
        Text.Font = GameFont.Small;
        float badgeWidth = badge != null ? Mathf.Ceil(Text.CalcSize(badge).x) + 16f : 0f;
        float textWidth = width - PageRowPad * 2f - badgeWidth;
        float subHeight = string.IsNullOrEmpty(subtitle) ? 0f : Text.CalcHeight(subtitle, textWidth);
        float height = PageRowPad * 2f + 24f + subHeight;
        var row = new Rect(0f, y, width, height);
        if (expanded) DrawRoundedBox(row, ActiveRowColor, Color.clear, 10f);
        else if (Mouse.IsOver(row)) DrawRoundedBox(row, DropdownHoverColor, Color.clear, 10f);

        GUI.color = TitleColor;
        Text.WordWrap = false;
        Widgets.Label(new Rect(PageRowPad, y + PageRowPad, textWidth, 24f), "<b>" + EscapeRichText(title.Truncate(textWidth)) + "</b>");
        Text.WordWrap = true;
        if (subHeight > 0f)
        {
            GUI.color = MutedTextColor;
            Widgets.Label(new Rect(PageRowPad, y + PageRowPad + 24f, textWidth, subHeight), subtitle);
        }
        if (badge != null)
        {
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = MutedTextColor;
            Widgets.Label(new Rect(width - PageRowPad - badgeWidth, y + PageRowPad, badgeWidth, 24f), badge);
            Text.Anchor = TextAnchor.UpperLeft;
        }
        GUI.color = Color.white;
        if (Widgets.ButtonInvisible(row)) ExpandedItem = expanded ? null : key;
        return height;
    }

    private static float DrawPageBody(float x, float y, float width, string text)
    {
        Text.Font = GameFont.Small;
        float h = Text.CalcHeight(text, width);
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(x, y, width, h), text);
        GUI.color = Color.white;
        return h;
    }

    private void DrawSkillsPage(Rect rect, AgentSkillCatalog catalog)
    {
        float header = DrawPageHeader(rect, "RimAgent.Page.Skills.Title".Translate(), "RimAgent.Page.Skills.Desc".Translate());
        var body = new Rect(rect.x, rect.y + header, rect.width, rect.height - header);
        if (catalog.Items.Count == 0)
        {
            DrawPageBody(body.x, body.y, body.width, "RimAgent.Page.Skills.Empty".Translate());
            return;
        }

        float width = BeginPageScroll(body);
        float y = 0f;
        string? use = null;
        foreach (AgentSkill skill in catalog.Items)
        {
            string name = skill.Frontmatter.Name;
            y += DrawPageRow(width, y, "skill:" + name, SkillLabel(name), SkillDescription(name, skill.Frontmatter.Description), badge: null, out bool expanded);
            if (!expanded)
            {
                y += PageRowGap;
                continue;
            }
            var useRect = new Rect(PageRowPad, y + 2f, 72f, PageButtonHeight);
            if (DrawPillButton(useRect, "RimAgent.Page.Skills.Use".Translate(), primary: true)) use = name;
            y += PageButtonHeight + 10f;
            string? content = SkillContent(skill);
            y += content == null
                ? DrawPageBody(PageRowPad, y, width - PageRowPad * 2f, "RimAgent.Page.Loading".Translate()) + 14f
                : DrawMarkdown("skill:" + name, content, PageRowPad, y, width - PageRowPad * 2f) + 6f;
        }
        EndPageScroll(y);

        if (use != null) InsertComposerText("$" + use + " ");
    }

    /// <summary>SKILL.md 在背景讀；讀完前回傳 null。顯示時去掉開頭的 YAML 前言，名稱與說明已在列上。</summary>
    private string? SkillContent(AgentSkill skill)
    {
        string name = skill.Frontmatter.Name;
        if (_skillContent.TryGetValue(name, out string? cached)) return cached;
        if (_skillLoad is { } pending && pending.Name == name)
        {
            if (!pending.Load.IsCompleted) return null;
#pragma warning disable VSTHRD002 // 上一行已確認 Task 完成，此處不會阻塞
            string content = pending.Load.Status == TaskStatus.RanToCompletion
                ? CleanSkillContent(pending.Load.Result)
                : pending.Load.Exception?.GetBaseException().Message ?? string.Empty;
#pragma warning restore VSTHRD002
            _skillContent[name] = content;
            _skillLoad = null;
            return content;
        }
        _skillLoad = (name, LoadSkillContentAsync(skill));
        return null;
    }

    private sealed class MarkdownBlock
    {
        public string? Rich;
        public IReadOnlyList<string[]>? Rows;
        public RimLLM_Framework.Mod.RimLLMMarkdownTable? Table;
        public float Width = -1f;
        public float Height;
    }

    /// <summary>跟對話回覆同一套轉換：一般段落用框架的 Markdown 轉 rich text，表格用框架的表格元件；排版結果依寬度快取，原文變了（記憶被改寫）才重新轉換。</summary>
    private float DrawMarkdown(string key, string markdown, float x, float y, float width)
    {
        List<MarkdownBlock> blocks;
        if (_markdownCache.TryGetValue(key, out (string Source, List<MarkdownBlock> Blocks) cached) && string.Equals(cached.Source, markdown, StringComparison.Ordinal))
        {
            blocks = cached.Blocks;
        }
        else
        {
            blocks = ParseMarkdown(markdown);
            _markdownCache[key] = (markdown, blocks);
        }
        float top = y;
        Text.Font = GameFont.Small;
        foreach (MarkdownBlock block in blocks)
        {
            if (!Mathf.Approximately(block.Width, width))
            {
                block.Width = width;
                if (block.Rows != null) block.Table = RimLLM_Framework.Mod.RimLLMMarkdownTable.Layout(block.Rows, width, RenderCell);
                block.Height = block.Table?.Height ?? MeasureRichHeight(block.Rich ?? string.Empty, width);
            }
            var rect = new Rect(x, y, width, block.Height);
            if (block.Table != null) block.Table.Draw(rect);
            else Widgets.Label(rect, block.Rich);
            y += block.Height + 8f;
        }
        return y - top;
    }

    private static List<MarkdownBlock> ParseMarkdown(string markdown)
    {
        var blocks = new List<MarkdownBlock>();
        foreach (RimLLM_Framework.Mod.RimLLMMarkdownSegment segment in RimLLM_Framework.Mod.RimLLMMarkdownTable.Split(ReplyMarkdown.EscapeAngleBrackets(markdown)))
        {
            if (segment.IsTable && segment.Rows is { Count: > 0 } rows)
            {
                blocks.Add(new MarkdownBlock { Rows = rows });
                continue;
            }
            string rich = RenderReply(segment.Markdown);
            if (rich.Trim().Length > 0) blocks.Add(new MarkdownBlock { Rich = ColorTagPrefix + TextHex + ">" + rich.Trim() + ColorTagClose });
        }
        return blocks;
    }

    private static async Task<string> LoadSkillContentAsync(AgentSkill skill) => await skill.GetContentAsync(CancellationToken.None).ConfigureAwait(false);

    internal static string CleanSkillContent(string content)
    {
        string text = (content ?? string.Empty).TrimStart('﻿');
        if (text.StartsWith("---", StringComparison.Ordinal))
        {
            int end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
            if (end >= 0)
            {
                int next = text.IndexOf('\n', end + 4);
                text = next < 0 ? string.Empty : text[(next + 1)..];
            }
        }
        text = StripSynthesizedBlock(text, "available_resources");
        text = StripSynthesizedBlock(text, "available_scripts");
        return text.Trim();
    }

    private static string StripSynthesizedBlock(string text, string tagName)
    {
        string open = "<" + tagName + ">";
        string close = "</" + tagName + ">";
        string selfClosing = "<" + tagName + " />";
        int idx = text.IndexOf(open, StringComparison.Ordinal);
        if (idx >= 0)
        {
            int end = text.IndexOf(close, idx + open.Length, StringComparison.Ordinal);
            if (end >= 0) return text[..idx] + text[(end + close.Length)..];
        }
        int selfIdx = text.IndexOf(selfClosing, StringComparison.Ordinal);
        return selfIdx >= 0 ? text[..selfIdx] + text[(selfIdx + selfClosing.Length)..] : text;
    }

    private void DrawMemoryPage(Rect rect, ScopedMemoryStore memory)
    {
        float header = DrawPageHeader(rect, "RimAgent.Page.Memory.Title".Translate(), "RimAgent.Page.Memory.Desc".Translate());
        var body = new Rect(rect.x, rect.y + header, rect.width, rect.height - header);
        float width = BeginPageScroll(body);
        float y = DrawMemorySection(width, 0f, "RimAgent.Page.Memory.Save".Translate(), "memory:save:", memory.SaveScope);
        y = DrawMemorySection(width, y + SidebarSectionGap, "RimAgent.Page.Memory.Global".Translate(), "memory:global:", memory.GlobalScope);
        EndPageScroll(y);
    }

    // 兩個範圍可以有同名檔，展開與排版快取的 key 要帶範圍。
    private float DrawMemorySection(float width, float y, string title, string keyPrefix, AgentMemoryStore store)
    {
        IReadOnlyList<MemoryFileInfo> files = MemoryFiles(store);
        y = SidebarHeading(width, y, title, files.Count.ToString(CultureInfo.InvariantCulture), GameFont.Small);
        if (files.Count == 0) return y + DrawPageBody(0f, y, width, "RimAgent.Page.Memory.Empty".Translate()) + 4f;
        foreach (MemoryFileInfo file in files)
        {
            y += DrawPageRow(width, y, keyPrefix + file.Name, file.Name, file.Description, badge: null, out bool expanded);
            if (expanded) y += DrawMarkdown(keyPrefix + file.Name, store.TryRead(file.Name) ?? string.Empty, PageRowPad, y + 4f, width - PageRowPad * 2f) + 10f;
            else y += PageRowGap;
        }
        return y;
    }

    // 每個 OnGUI 事件都會畫一次；同一幀只取一次清單，也讓 Layout 與 Repaint 看到同一份列。
    private IReadOnlyList<MemoryFileInfo> MemoryFiles(AgentMemoryStore store)
    {
        if (_memoryFilesFrame != Time.frameCount)
        {
            _memoryFiles.Clear();
            _memoryFilesFrame = Time.frameCount;
        }
        if (!_memoryFiles.TryGetValue(store, out IReadOnlyList<MemoryFileInfo>? files))
        {
            files = store.DescribedFiles();
            _memoryFiles[store] = files;
        }
        return files;
    }

    private void DrawMcpPage(Rect rect, McpManager? mcp)
    {
        float header = DrawPageHeader(rect, "RimAgent.Page.Mcp.Title".Translate(), "RimAgent.Page.Mcp.Desc".Translate());
        var body = new Rect(rect.x, rect.y + header, rect.width, rect.height - header);
        CollectMcpListing();
        string? error = mcp?.LoadError;
        IReadOnlyList<McpServerListing> servers = mcp?.ServerStates() ?? [];
        if (servers.Count == 0)
        {
            DrawPageBody(body.x, body.y, body.width, error != null ? "RimAgent.Page.Mcp.Unavailable".Translate(error).ToString() : "RimAgent.Page.Mcp.Empty".Translate().ToString());
            return;
        }

        float top = DrawMcpLoadHeader(body, mcp);
        DrawMcpServerList(new Rect(body.x, top, body.width, body.yMax - top), servers);
    }

    private float DrawMcpLoadHeader(Rect body, McpManager? mcp)
    {
        bool allowed = RimAgentMod.Settings?.GetAllow(ToolCategory.Mcp) ?? false;
        bool loading = _mcpLoad != null;
        string loadLabel = (loading ? "RimAgent.Page.Mcp.Loading" : "RimAgent.Page.Mcp.Load").Translate();
        var loadRect = new Rect(body.x, body.y, Mathf.Max(120f, MeasureTiny(loadLabel) + 28f), PageButtonHeight + 4f);
        if (DrawPillButton(loadRect, loadLabel, primary: true, enabled: allowed && !loading) && mcp != null)
        {
            _mcpLoadError = null;
            _mcpLoad = mcp.ListServersAsync(CancellationToken.None);
        }
        float top = loadRect.yMax + 10f;
        string? hint = !allowed ? "RimAgent.Page.Mcp.NotAllowed".Translate().ToString() : _mcpLoadError;
        if (hint != null) top += DrawPageBody(body.x, top, body.width, hint) + 8f;
        return top;
    }

    private void DrawMcpServerList(Rect scroll, IReadOnlyList<McpServerListing> servers)
    {
        float width = BeginPageScroll(scroll);
        float y = 0f;
        foreach (McpServerListing state in servers)
        {
            McpServerListing shown = LoadedListing(state);
            bool loaded = !ReferenceEquals(shown, state);
            string badge = loaded && shown.Error == null
                ? "RimAgent.Page.Mcp.ToolCount".Translate(shown.Tools.Count)
                : ("RimAgent.Page.Mcp.State." + shown.State).Translate();
            y += DrawPageRow(width, y, "mcp:" + shown.Name, shown.Name, shown.Error, badge, out bool expanded);
            if (!expanded)
            {
                y += PageRowGap;
                continue;
            }
            if (loaded) y = DrawMcpTools(width, y + 4f, shown.Tools) + 14f;
            else y += DrawPageBody(PageRowPad, y + 4f, width - PageRowPad * 2f, "RimAgent.Page.Mcp.NotLoaded".Translate()) + 18f;
        }
        EndPageScroll(y);
    }

    private McpServerListing LoadedListing(McpServerListing state)
    {
        if (_mcpListing == null || state.State == McpServerListing.Disabled) return state;
        return _mcpListing.FirstOrDefault(l => string.Equals(l.Name, state.Name, StringComparison.OrdinalIgnoreCase)) ?? state;
    }

    private void CollectMcpListing()
    {
        if (_mcpLoad is not { IsCompleted: true } done) return;
        _mcpLoad = null;
#pragma warning disable VSTHRD002 // 呼叫端已確認 Task 完成，此處不會阻塞
        if (done.Status == TaskStatus.RanToCompletion) _mcpListing = done.Result;
#pragma warning restore VSTHRD002
        else _mcpLoadError = done.Exception?.GetBaseException().Message;
    }

    private static float DrawMcpTools(float width, float y, IReadOnlyList<McpServerTool> tools)
    {
        if (tools.Count == 0) return y + DrawPageBody(PageRowPad, y, width - PageRowPad * 2f, "RimAgent.Page.Mcp.NoTools".Translate());
        float w = width - PageRowPad * 2f - 12f;
        foreach (McpServerTool tool in tools)
        {
            Text.Font = GameFont.Small;
            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(PageRowPad + 12f, y, w, 22f), tool.Name);
            y += 22f;
            if (tool.Description.Length > 0)
            {
                float h = Text.CalcHeight(tool.Description, w);
                GUI.color = MutedTextColor;
                Widgets.Label(new Rect(PageRowPad + 12f, y, w, h), tool.Description);
                y += h;
            }
            y += 6f;
        }
        GUI.color = Color.white;
        return y;
    }
}
