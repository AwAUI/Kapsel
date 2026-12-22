using System.Text.Json;

namespace Kapsel.Core;

public sealed record RemoteStatus(string Account, string Repository, string Ref, string Workflow, string Commit)
{
    public override string ToString() => $"{Account} · {Repository}@{Ref} · {Commit[..8]} · {Workflow} 已启用";
}

/// <summary>Uses the official CLI's existing GitHub.com session. No credentials in the recipe or build history.</summary>
public sealed class GitHubActions
{
    readonly Func<string[], CancellationToken, Task<string>> _gh;
    readonly TimeSpan _poll;
    public GitHubActions() : this((args, ct) => Builder.RunProcess(Path.GetTempPath(), "gh", args, ct), TimeSpan.FromSeconds(6)) { }
    internal GitHubActions(Func<string[], CancellationToken, Task<string>> gh, TimeSpan poll) => (_gh, _poll) = (gh, poll);

    public async Task<RemoteStatus> ProbeAsync(RemoteOptions options, CancellationToken token)
    {
        if (Planning.RemoteProblem(options) is { } problem) throw new InvalidDataException(problem);
        var repo = "repos/" + options.Repository;
        var account = await _gh(["api", "user", "--jq", ".login"], token);
        var state = await _gh(["api", $"{repo}/actions/workflows/{options.Workflow}", "--jq", ".state"], token);
        if (state.Trim() != "active") throw new InvalidDataException("工作流未启用。请先提交并启用工作流。");
        var sha = (await _gh(["api", $"{repo}/commits/{Uri.EscapeDataString(options.Ref)}", "--jq", ".sha"], token)).Trim();
        if (string.IsNullOrWhiteSpace(account) || sha.Length != 40 || !sha.All(Uri.IsHexDigit))
            throw new InvalidDataException("GitHub 未返回有效的登录账户或提交编号。");
        return new(account.Trim(), options.Repository, options.Ref, options.Workflow, sha);
    }

    internal sealed record Run(long DatabaseId, string DisplayTitle, string HeadSha, string Status, string? Conclusion, Job[]? Jobs);
    internal sealed record Job(string Status, string? Conclusion, Step[]? Steps);
    internal sealed record Step(string Name, string Status, string? Conclusion);

    internal async Task<Outcome> DispatchAsync(RemoteOptions remote, Target target, BuildRoute route, string hash,
        Action<BuildEvent> report, Func<string, CancellationToken, Task<Outcome>> receive, CancellationToken token)
    {
        if (Planning.RemoteProblem(remote) is { } problem) throw new InvalidDataException(problem);
        var repo = remote.Repository;
        var id = Guid.NewGuid().ToString("N");
        var title = "Kapsel " + id;
        string? number = null, url = null, commit = null;
        bool dispatched = false, completed = false;
        void Notify(string stage, string message) => report(new(target.Key, stage, message));
        Task<string> Gh(CancellationToken ct, params string[] args) => _gh([.. args, "--repo", repo], ct);
        Outcome Failure(string status, string message) => new(target.Key, status, null, message, [], RunUrl: url, Commit: commit);
        // Never select 'the latest run'. Only a dispatch bearing this random request ID can be watched or cancelled.
        async Task<bool> FindRun(CancellationToken ct)
        {
            var list = await Gh(ct, "run", "list", "--event", "workflow_dispatch", "--workflow", remote.Workflow,
                "--limit", "100", "--json", "databaseId,displayTitle,headSha");
            var match = JsonSerializer.Deserialize(list, CoreJson.Wire.RunArray)?.SingleOrDefault(r => r.DisplayTitle == title);
            if (match is not { DatabaseId: > 0 }) return false;
            if (match.HeadSha != commit) throw new InvalidDataException("分支或标签已指向其他提交，请确认后重新派发。");
            number = match.DatabaseId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            url = $"https://github.com/{repo}/actions/runs/{number}";
            Notify("已派发", url + " · " + commit);
            return true;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(60));
        var ct = timeout.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            Notify("检查远程构建", $"{repo}@{remote.Ref} · {remote.Workflow}");
            commit = (await ProbeAsync(remote, ct)).Commit;
            ct.ThrowIfCancellationRequested();
            Notify("请求远程构建", $"{repo}@{remote.Ref} · {remote.Workflow} · {title}");
            dispatched = true;
            await Gh(ct, "workflow", "run", remote.Workflow, "--ref", remote.Ref, "-f", "target=" + target.Key, "-f", "arch=" + target.Architecture,
                "-f", "publish_mode=" + (route.Mode == "mobile" ? "" : route.Mode), "-f", "executor=" + route.Executor,
                "-f", "request_id=" + id, "-f", "recipe_hash=" + hash, "-f", "expected_commit=" + commit);
            for (int attempt = 0; !await FindRun(ct); attempt++)
            {
                if (attempt >= 15) throw new IOException($"未找到 {title}，请检查工作流版本及 GitHub Actions 记录。");
                await Task.Delay(_poll, ct);
            }
            string? last = null;
            while (true)
            {
                var json = await Gh(ct, "run", "view", number!, "--json", "databaseId,displayTitle,status,conclusion,headSha,jobs");
                var run = JsonSerializer.Deserialize(json, CoreJson.Wire.Run);
                if (run == null || run.DatabaseId.ToString() != number || run.DisplayTitle != title || run.HeadSha != commit)
                    throw new InvalidDataException("远程运行标识或提交发生变化，已停止跟踪。");
                var steps = (run.Jobs ?? []).SelectMany(j => j.Steps ?? []).ToArray();
                if (run.Status == "completed")
                {
                    completed = true;
                    if (run.Conclusion == "cancelled") return Failure("cancelled", "远程运行已取消");
                    if (run.Conclusion != "success" || run.Jobs?.Any(j => j.Conclusion == "success") != true)
                        return Failure("failed", $"远程运行 {run.Conclusion}：" + (steps.FirstOrDefault(s => s.Conclusion == "failure")?.Name ?? "请核对工作流目标、节点和日志"));
                    break;
                }
                var progress = steps.FirstOrDefault(s => s.Status == "in_progress")?.Name ?? run.Status;
                if (last != progress) Notify(run.Status == "in_progress" ? "远程构建" : "等待节点", progress);
                last = progress;
                await Task.Delay(_poll, ct);
            }
            Notify("下载产物", target.Key);
            var stage = Directory.CreateTempSubdirectory("kapsel-actions-");
            try
            {
                await Gh(ct, "run", "download", number!, "--name", target.Key.Replace(':', '-'), "--dir", stage.FullName);
                Notify("校验交付", "核对目标、发布模式与 SHA-256");
                return (await receive(stage.FullName, ct)) with { RunUrl = url, Commit = commit };
            }
            finally { stage.Delete(true); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var status = token.IsCancellationRequested ? "cancelled" : "failed";
            var message = token.IsCancellationRequested ? "已停止本次构建。" : "等待远程构建超时。";
            if (completed || !dispatched) return Failure(status, message);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                if (number == null && !await FindRun(cancel.Token)) return Failure(status, message + $"未确认运行编号，请在 GitHub 检查 {title}。");
                await Gh(cancel.Token, "run", "cancel", number!);
                return Failure(status, message + "已发送远程取消请求。");
            }
            catch (Exception) { return Failure(status, message + $"远程取消未确认，请在 GitHub 检查 {title}。"); }
        }
        catch (Exception ex)
        {
            return Failure("failed", ex.Message + (completed || !dispatched ? "" : $" 请在 GitHub 检查 {title}。"));
        }
    }
}
