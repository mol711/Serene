#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Input;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Minimal developer chat panel for A4 verification (to be replaced by the chat UI in A7).
public partial class MainWindow
{
    private void StartAgentIntegration()
    {
        agentRuntime.StatusChanged += status => Dispatcher.InvokeAsync(() => ShowAgentStatus(status));
        agentCoordinator.ActionResultSent += result => Dispatcher.InvokeAsync(() => ShowActionResult(result));
        ShowInitialHistory();
        ShowAgentStatus(AgentSessionStatus.Starting);
        agentRuntime.Start();
    }

    private void ShowInitialHistory()
    {
        IReadOnlyList<ConversationEntry> history = personaStore.LoadConversationDisplayCopy();
        if (history.Count == 0) return;
        ConversationEntry last = history[^1];
        AgentReplyText.Text = $"（履歴 {history.Count} 件）前回: {last.Reply.Text}";
    }

    private void ShowAgentStatus(AgentSessionStatus status)
    {
        string mode = agentRuntime.IsInProcess ? "1プロセス" : "Pipe A";
        switch (status)
        {
            case AgentSessionStatus.Starting:
                AgentStatus.Text = $"AI を起動中…（{mode}）";
                RestartAgentButton.Visibility = Visibility.Collapsed;
                break;
            case AgentSessionStatus.Ready:
                AgentStatus.Text = $"AI と接続中（{mode}）";
                RestartAgentButton.Visibility = Visibility.Collapsed;
                break;
            case AgentSessionStatus.Reconnecting:
                AgentStatus.Text = "AI が停止しています。再起動中…";
                RestartAgentButton.Visibility = Visibility.Collapsed;
                break;
            case AgentSessionStatus.VersionMismatch:
                AgentStatus.Text = "AI の版が合いません。";
                RestartAgentButton.Visibility = Visibility.Visible;
                break;
            case AgentSessionStatus.Failed:
                AgentStatus.Text = $"AI を起動できません（ログ: {sessionLog.LogPath}）";
                RestartAgentButton.Visibility = Visibility.Visible;
                break;
            case AgentSessionStatus.Stopped:
                AgentStatus.Text = "AI は停止中";
                RestartAgentButton.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ShowActionResult(ActionResultPayload result)
    {
        string reason = string.IsNullOrEmpty(result.Reason) ? string.Empty : $" / {result.Reason}";
        string seat = string.IsNullOrEmpty(result.FurnitureId) ? string.Empty : $" ({result.FurnitureId})";
        AgentActionText.Text = $"Intent結果: {result.Status}{reason}{seat}";
    }

    private void RestartAgent_Click(object sender, RoutedEventArgs e) => agentRuntime.Restart();

    private void DialogueInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = SendDialogueAsync();
        }
    }

    private async void SendDialogue_Click(object sender, RoutedEventArgs e) => await SendDialogueAsync();

    private async Task SendDialogueAsync()
    {
        string text = DialogueInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        SendDialogueButton.IsEnabled = false;
        AgentActionText.Text = string.Empty;
        try
        {
            DialogueReplyPayload reply = await agentRuntime.SendUserMessageAsync(text, cancellationToken: lifetime.Token);
            string emotion = reply.Emotion?.Dominant ?? "-";
            AgentReplyText.Text = $"{reply.Text}  [emotion: {emotion}]";
            // Clear input only on success; keep text on failure so the user can retry (message-contract 7.2, 8).
            DialogueInput.Clear();
        }
        catch (TimeoutException)
        {
            AgentReplyText.Text = DialogueErrorFormatter.FormatTimeout();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ContractErrorException ex)
        {
            string? formatted = DialogueErrorFormatter.Format(ex.Error);
            if (formatted is not null)
                AgentReplyText.Text = formatted;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException)
        {
            AgentReplyText.Text = $"送信できませんでした: {ex.Message}";
        }
        finally
        {
            SendDialogueButton.IsEnabled = true;
        }
    }
}
