using ShiroBot.Model.QQ;
using ShiroBot.SDK.Abstractions;
using ShiroBot.SDK.Core;

using ShiroBot.SDK.Models;
using ShiroBot.SDK.Plugin;

[assembly: RequiresShiroBotPackage("shirobot.model.qq", MinimumVersion = "0.9.8")]

[assembly: ShiroBotApiCompatibility("0.9.2", "0.9.2")]

namespace ShiroBot.Plugin.VideoPreviewer;

[BotPlugin(id:"VideoPreviewer",
        Models = [BotPlatform.QQ],
        Description = "视频预览插件",
        Author = "greepar",
        Category = PluginCategory.Utility,
        Version = "1.1.1",
        GithubRepo = "ShirokaProject/Shriobot.Plugin.VideoPreviewer",
        IsPluginSingleFile = true,
        SharedAssemblies = "ShiroBot.Model.QQ")]
public sealed class VideoPreviewPlugin : PluginBase
{
    private readonly CancellationTokenSource _unloadCancellation = new();
    private readonly Lock _recallTasksLock = new();
    private readonly List<Task> _recallTasks = [];

    public override string Name => "VideoPreviewPlugin";
    
    private static readonly HashSet<string> SupportedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".flv", ".webm"
    };

    protected override Task LoadAsync()
    {
        DirectCommands.MapAll(async message =>
        {
            var targetSegment = message.Segments.FirstOrDefault(s => s is FileSegment or VideoSegment);
        
            switch (targetSegment)
            {
                case VideoSegment videoSegment:
                {
                    var videoUrl = videoSegment.Uri;
                    if (string.IsNullOrWhiteSpace(videoUrl)) return;
                    var previewUrl =  $"https://pv.qwq.lu/?url={videoUrl}";
                    BotLog.Info($"生成视频预览链接: {previewUrl}");
                    var response = await Context.Message.ReplyAsync(message, $"视频预览链接: {previewUrl}");
                    ScheduleRecallMessage(response.Reference ?? new MessageReference(message.Reference.InstanceId, message.Channel, response.MessageId), response);
                    break;
                }
                case FileSegment fileSegment:
                {
                    //check if is video
                    var fileExtension = Path.GetExtension(fileSegment.FileName);
                    var qqFile = GetQqFile(message, fileSegment.ResourceId);
                    var fileApi = Context.GetAdapterExtension<IQFileApi>();
                    if (fileExtension is null || !SupportedVideoExtensions.Contains(fileExtension) ||
                        string.IsNullOrEmpty(fileSegment.ResourceId) ||
                        string.IsNullOrEmpty(qqFile?.FileHash) ||
                        fileApi is null ||
                        string.IsNullOrWhiteSpace(message.Sender.Id)) return;
                    var downloadUrl = await fileApi.GetPrivateFileDownloadUrlAsync(
                        message.Sender.Id, fileSegment.ResourceId, qqFile.FileHash);
                    var previewUrl = $"https://pv.qwq.lu/?url={Uri.EscapeDataString(downloadUrl)}";
                    BotLog.Info($"生成视频预览链接: {previewUrl}");
                    var response = await Context.Message.ReplyAsync(message, $"视频预览链接: {previewUrl}");
                    ScheduleRecallMessage(response.Reference ?? new MessageReference(message.Reference.InstanceId, message.Channel, response.MessageId), response);
                    break;
                }
            }
        });
        
        GroupCommands.MapExact("v", async message =>
        {
            var quote = message.GetQuote();
            if (quote is null) return;

            var replyMessage = await Context.Message.GetMessageAsync(message.Channel, quote.MessageId);
            var targetReplyContentSegment =
                replyMessage?.Segments.FirstOrDefault(s => s is FileSegment or VideoSegment);
            
            switch (targetReplyContentSegment)
            {
                case FileSegment fileSegment:
                {
                    var fileExtension = Path.GetExtension(fileSegment.FileName);
                    var fileApi = Context.GetAdapterExtension<IQFileApi>();
                    if (fileExtension is null || !SupportedVideoExtensions.Contains(fileExtension) ||
                        string.IsNullOrEmpty(fileSegment.ResourceId) ||
                        fileApi is null ||
                        message.Channel.Type != ChannelType.Group) return;
                    var downloadUrl = await fileApi.GetGroupFileDownloadUrlAsync(message.Channel.Id, fileSegment.ResourceId);
                    var previewUrl = $"https://pv.qwq.lu/?url={Uri.EscapeDataString(downloadUrl)}";
                    BotLog.Info($"生成视频预览链接: {previewUrl}");
                    var response =  await Context.Message.ReplyAsync(message, $"视频预览链接: {previewUrl}\n(链接将在2min内撤回)");
                    ScheduleRecallMessage(response.Reference ?? new MessageReference(message.Reference.InstanceId, message.Channel, response.MessageId), response);
                    break;
                }
                case VideoSegment videoSegment:
                {
                    var fileUrl = videoSegment.Uri;
                    if (string.IsNullOrWhiteSpace(fileUrl) && !string.IsNullOrEmpty(videoSegment.ResourceId))
                        fileUrl = await Context.Message.GetResourceUrlAsync(videoSegment.ResourceId);
                    if (string.IsNullOrWhiteSpace(fileUrl)) return;
                    var previewUrl = $"https://pv.qwq.lu/?url={Uri.EscapeDataString(fileUrl)}";
                    BotLog.Info($"生成视频预览链接: {previewUrl}");
                    var response =  await Context.Message.ReplyAsync(message, $"视频预览链接: {previewUrl}\n(链接将在2min内撤回)");
                    ScheduleRecallMessage(response.Reference ?? new MessageReference(message.Reference.InstanceId, message.Channel, response.MessageId), response);
                    break;
                }
                default:
                    return;
            }
        });
        return Task.CompletedTask;
    }
    
    private static QIncomingFile? GetQqFile(MessageEvent message, string? resourceId)
    {
        if (message.Raw is not QIncomingMessage qqMessage) return null;
        return qqMessage.Segments.OfType<QIncomingFile>()
            .FirstOrDefault(file => file.FileId == resourceId);
    }

    private void ScheduleRecallMessage(MessageReference reference, SentMessage response)
    {
        var task = ScheduleRecallMessageAsync(reference, response, _unloadCancellation.Token);
        lock (_recallTasksLock)
        {
            _recallTasks.Add(task);
        }

        _ = task.ContinueWith(
            completedTask =>
            {
                lock (_recallTasksLock)
                {
                    _recallTasks.Remove(completedTask);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task ScheduleRecallMessageAsync(
        MessageReference reference,
        SentMessage response,
        CancellationToken cancellationToken,
        int delaySeconds = 100)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            using var _ = Context.UseInstance(reference.InstanceId);
            BotLog.Info($"撤回会话{reference.Channel.Id}的视频预览消息。");
            await Context.Message.DeleteMessageAsync(reference);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Plugin unload cancels pending recalls before Context is released.
        }
        catch (Exception e)
        {
            foreach (var owner in Context.OwnerList)
            {
                try
                {
                    using var ownerScope = Context.UseInstance(owner.InstanceId);
                    await Context.Message.SendDirectMessageAsync(
                        owner.UserId, $"会话{reference.Channel.Id}的视频预览消息撤回失败了: {e.Message}");
                }
                catch (Exception notificationError)
                {
                    BotLog.Warning($"无法通知所有者 {owner.InstanceId}/{owner.UserId}: {notificationError.Message}");
                }
            }
            BotLog.Error($"会话{reference.Channel.Id}的视频预览消息撤回失败了: {e}");
        }
    }
    
    protected override async Task OnUnloadAsync()
    {
        await _unloadCancellation.CancelAsync();
        Task[] recallTasks;
        lock (_recallTasksLock)
        {
            recallTasks = [.. _recallTasks];
        }

        await Task.WhenAll(recallTasks);
        _unloadCancellation.Dispose();
    }
}
