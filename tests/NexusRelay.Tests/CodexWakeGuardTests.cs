namespace NexusRelay.Tests;

/// <summary>
/// Offline unit tests for WakeCodex draft deferral, unique project-button scoping,
/// and Simplified Chinese new-chat label variants.
/// </summary>
public sealed class CodexWakeGuardTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();

    [Fact]
    public void Existing_user_draft_on_new_chat_is_deferred_while_relay_leftover_is_allowed()
    {
        string wake = AppAutomation.WakeText(["20261201T171943131-406353"]);
        Assert.True(AppAutomation.ShouldDeferExistingDraft(null, "Unsent user draft in any project"));
        Assert.True(AppAutomation.ShouldDeferExistingDraft(null, wake + " user edit"));
        Assert.False(AppAutomation.ShouldDeferExistingDraft(null, ""));
        Assert.False(AppAutomation.ShouldDeferExistingDraft(null, "   \r\n  "));
        Assert.False(AppAutomation.ShouldDeferExistingDraft(null, wake));
        Assert.False(AppAutomation.ShouldDeferExistingDraft("existing-conversation-id", "Draft inside an existing thread"));
    }

    [Fact]
    public void Unique_project_button_script_scopes_to_project_id_and_rejects_ambiguous_matches()
    {
        string scoped = AppAutomation.UniqueProjectButtonScript("proj-123", CodexLabels.For("newChatIn", "NexusRelay"));
        Assert.Contains("[data-sidebar-project-container-id]", scoped);
        Assert.Contains("\"project:proj-123\"", scoped);
        Assert.Contains("roots.length!==1", scoped);
        Assert.Contains("buttons.length===1?buttons[0]:null", scoped);

        string unscoped = AppAutomation.UniqueProjectButtonScript(null, CodexLabels.For("newChatIn", "NexusRelay"));
        Assert.Contains("b.length===1?b[0]:null", unscoped);
    }

    [Fact]
    public void Hidden_topic_row_is_retried_after_the_sidebar_opens()
    {
        bool reopened = false;
        int probes = 0, clicks = 0;
        Assert.True(AppAutomation.EnsureTopicRowVisible(() => ++probes == 3, () => ++clicks == 1, ref reopened));
        Assert.True(reopened);
        Assert.Equal(1, clicks);
    }

    [Theory]
    [InlineData(true, false, true, 0)]
    [InlineData(false, false, false, 1)]
    [InlineData(false, true, false, 1)]
    public void Only_a_sidebar_opened_by_relay_needs_restoration(bool visible, bool canExpand, bool expected, int expectedClicks)
    {
        bool reopened = false;
        int clicks = 0;
        bool Show() { clicks++; return canExpand; }
        Assert.Equal(expected, AppAutomation.EnsureTopicRowVisible(() => visible, Show, ref reopened, 0));
        Assert.Equal(expectedClicks, clicks);
        Assert.Equal(!visible && canExpand, reopened);
    }

    [Fact]
    public void Codex_labels_include_both_simplified_chinese_new_chat_in_project_variants()
    {
        string[] labels = CodexLabels.For("newChatIn", "NexusRelay");
        Assert.Contains("在 NexusRelay 中开始新聊天", labels);
        Assert.Contains("在 NexusRelay 中开启新聊天", labels);
        Assert.Contains("Start new chat in NexusRelay", labels);
    }
}
