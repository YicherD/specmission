using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using SpecMission.Core.State;

namespace SpecMission.Core.Llm
{
    /// <summary>
    /// IChatClient 委托包装：对限流 / 5xx / 超时 / 网络错误做有界指数退避重试。
    /// 流式只在「首块之前」失败时重试——首块已产出后再重来会导致 UI 重复显示，故直接抛出。
    /// 工具执行结果（非 0 退出等）不是异常，不受此层影响。
    /// </summary>
    public sealed class RetryChatClient : DelegatingChatClient
    {
        private readonly int _maxRetries;
        private readonly int _baseDelayMs;

        public RetryChatClient(IChatClient inner, LlmConfig config) : base(inner)
        {
            _maxRetries = Math.Clamp(config.MaxRetries, 0, 8);
            _baseDelayMs = Math.Max(100, config.RetryBaseDelayMs);
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken = default)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (attempt >= _maxRetries || cancellationToken.IsCancellationRequested || !IsRetryable(ex))
                        throw;
                    var delay = await WaitAsync(attempt, ex, cancellationToken).ConfigureAwait(false);
                    AppLog.Write($"llm retry (non-stream) attempt={attempt + 1} delayMs={delay} reason={ex.GetType().Name}");
                }
            }
        }

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken = default)
            => StreamWithRetry(messages, options, cancellationToken);

        private async IAsyncEnumerable<ChatResponseUpdate> StreamWithRetry(
            IEnumerable<ChatMessage> messages, ChatOptions? options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            for (var attempt = 0; ; attempt++)
            {
                IAsyncEnumerator<ChatResponseUpdate> enumerator;
                try
                {
                    enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                    // 只把「首块」纳入重试：此前失败没有任何内容产出，重来安全。
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        await enumerator.DisposeAsync().ConfigureAwait(false);
                        yield break;
                    }
                }
                catch (Exception ex)
                {
                    if (attempt >= _maxRetries || cancellationToken.IsCancellationRequested || !IsRetryable(ex))
                        throw;
                    var delay = await WaitAsync(attempt, ex, cancellationToken).ConfigureAwait(false);
                    AppLog.Write($"llm retry (stream) attempt={attempt + 1} delayMs={delay} reason={ex.GetType().Name}");
                    continue;
                }

                // 首块已产出，逐块 yield 保持流式体验；后续失败直接抛出，避免重复输出。
                try
                {
                    do
                    {
                        yield return enumerator.Current;
                    }
                    while (await enumerator.MoveNextAsync().ConfigureAwait(false));
                }
                finally
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
                yield break;
            }
        }

        private static bool IsRetryable(Exception ex)
        {
            var current = ex;
            while (current != null)
            {
                if (current is OperationCanceledException) return false; // 用户取消 / 明确超时取消
                if (current is HttpRequestException hre && hre.StatusCode.HasValue)
                    return IsRetryableStatus(hre.StatusCode.Value);
                var msg = current.Message ?? "";
                if (Contains(msg, "429", "Too Many Requests", "rate limit")) return true;
                if (Contains(msg, "500", "502", "503", "504", "Service Unavailable", "Timeout", "timed out")) return true;
                if (Contains(msg, "401", "403", "Unauthorized", "content_filter", "content filter")) return false;
                current = current.InnerException;
            }
            return ex is HttpRequestException || ex is System.IO.IOException;
        }

        private static bool Contains(string msg, params string[] tokens)
        {
            foreach (var t in tokens)
                if (msg.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool IsRetryableStatus(HttpStatusCode status)
            => status == HttpStatusCode.TooManyRequests || (int)status >= 500;

        private async Task<int> WaitAsync(int attempt, Exception ex, CancellationToken ct)
        {
            var delay = _baseDelayMs * Math.Pow(2, Math.Min(attempt, 6));
            var jitter = 0.7 + Random.Shared.NextDouble() * 0.6; // ±30%
            var ms = (int)Math.Min(delay * jitter, 60000);
            var retryAfter = ExtractRetryAfterSeconds(ex);
            if (retryAfter > 0) ms = Math.Max(ms, retryAfter * 1000);
            await Task.Delay(ms, ct).ConfigureAwait(false);
            return ms;
        }

        private static int ExtractRetryAfterSeconds(Exception ex)
        {
            var current = ex;
            while (current != null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    current.Message ?? "", @"[Rr]etry[-\s]?[Aa]fter[:\s]*(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out var s) && s > 0 && s <= 300)
                    return s;
                current = current.InnerException;
            }
            return 0;
        }
    }
}
