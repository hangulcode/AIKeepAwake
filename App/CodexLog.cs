using System.IO;
using System.Text.Json;

namespace AIKeepAwake;

internal enum Activity { Idle, Working, Waiting, Unknown }

// 한 파일은 한 스레드의 기록이다. 마지막 상태 이벤트를 찾은 뒤에는 새로 붙은 범위만 확인한다.
// 여러 GB인 파일이나 큰 도구 출력이 있어도 한 번에 블록 하나와 줄의 앞부분만 사용한다.
internal sealed class CodexLog
{
    private const int BlockSize = 65536;
    private const int HeaderSize = 1024;
    private long offset;
    private long length = -1;
    private int checkpoint;
    private DateTime created, modified;
    private Activity activity;

    public Activity Read(FileInfo file, byte[] buffer)
    {
        if (file.CreationTimeUtc != created || file.Length < length ||
            (file.Length == length && file.LastWriteTimeUtc != modified))
        {
            offset = 0;
            activity = Activity.Idle;
        }
        else if (file.Length == length) return activity;

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
        long end = Math.Min(file.Length, stream.Length);
        // 같은 경로가 잘린 뒤 기존 길이보다 더 길어졌을 때도 다시 동기화한다.
        if (end < offset || (offset > 0 && Fingerprint(stream, offset) != checkpoint))
        {
            offset = 0;
            activity = Activity.Idle;
        }
        long next = offset;
        bool foundEnd = false;
        long lineEnd = 0;
        // 다음 블록에서 잘린 줄을 판독하려고 앞서 읽은 블록의 첫 바이트들을 남긴다.
        int suffix = 0;
        bool found = false, resumed = false;
        bool ApplyEvent(Activity? value)
        {
            if (!value.HasValue) return false;
            activity = resumed && value == Activity.Waiting ? Activity.Working : value.Value;
            return true;
        }
        while (end > offset)
        {
            int count = (int)Math.Min(BlockSize, end - offset);
            long start = end - count;
            stream.Position = start;
            int dataStart = BlockSize - count;
            stream.ReadExactly(buffer.AsSpan(dataStart, count));
            var data = buffer.AsSpan(dataStart, count + suffix);
            for (int i = count - 1; i >= 0; i--)
            {
                if (data[i] != '\n') continue;
                long position = start + i;
                if (!foundEnd)
                {
                    // 저장 도중의 마지막 줄은 다음 검사에서 다시 읽는다.
                    foundEnd = true;
                    next = position + 1;
                }
                else if (ApplyEvent(Transition(data[(i + 1)..], lineEnd - position - 1, ref resumed)))
                {
                    found = true;
                    break;
                }
                lineEnd = position;
            }
            if (found) break;
            if (start == offset && foundEnd)
            {
                found = ApplyEvent(Transition(data, lineEnd - start, ref resumed));
                break;
            }
            suffix = Math.Min(HeaderSize, count);
            data[..suffix].CopyTo(buffer.AsSpan(BlockSize));
            end = start;
        }
        if (!found && resumed && activity == Activity.Waiting) activity = Activity.Working;
        checkpoint = Fingerprint(stream, next);
        offset = next;
        length = Math.Min(file.Length, stream.Length);
        modified = file.LastWriteTimeUtc;
        created = file.CreationTimeUtc;
        return activity;
    }

    private static int Fingerprint(FileStream stream, long end)
    {
        Span<byte> block = stackalloc byte[(int)Math.Min(128, end)];
        stream.Position = end - block.Length;
        stream.ReadExactly(block);
        var hash = new HashCode();
        hash.AddBytes(block);
        return hash.ToHashCode();
    }

    public static byte[] NewBuffer() => new byte[BlockSize + HeaderSize];

    private static Activity? Transition(ReadOnlySpan<byte> line, long size, ref bool resumed)
    {
        line = line[..(int)Math.Min(Math.Min(size, HeaderSize), line.Length)];
        if (line.StartsWith("\uFEFF"u8)) line = line[3..];
        if (line.IndexOf("\"event_msg\""u8) < 0 && line.IndexOf("\"response_item\""u8) < 0) return null;
        try
        {
            // 메시지 본문이나 도구 인자는 해석하지 않는다. 최상위 종류와 payload의 종류만 사용한다.
            var reader = new Utf8JsonReader(line, false, default);
            bool isEvent = false, isResponse = false, payload = false, call = false;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                if (reader.CurrentDepth == 1 && reader.ValueTextEquals("type"u8))
                {
                    if (!reader.Read()) break;
                    isEvent = reader.ValueTextEquals("event_msg"u8);
                    isResponse = reader.ValueTextEquals("response_item"u8);
                    if (!isEvent && !isResponse) return null;
                }
                else if (reader.CurrentDepth == 1)
                    payload = reader.ValueTextEquals("payload"u8);
                else if (payload && reader.CurrentDepth == 2 && reader.ValueTextEquals("type"u8))
                {
                    if (!reader.Read()) break;
                    if (isEvent)
                        return reader.GetString() switch
                        {
                            "task_started" or "turn_started" or "user_input_response" or
                            "approval_response" => Activity.Working,
                            "task_complete" or "turn_complete" or "turn_aborted" or
                            "turn_failed" or "shutdown_complete" => Activity.Idle,
                            "exec_approval_request" or "apply_patch_approval_request" or
                            "request_permissions" or "request_user_input" => Activity.Waiting,
                            _ => null
                        };
                    if (isResponse && reader.ValueTextEquals("function_call_output"u8))
                    {
                        // 완료 뒤 도착한 도구 출력만으로 새 작업이 시작되지는 않는다.
                        resumed = true;
                        return null;
                    }
                    call = isResponse && reader.ValueTextEquals("function_call"u8);
                    if (!call) return null;
                }
                else if (call && reader.CurrentDepth == 2 && reader.ValueTextEquals("name"u8))
                {
                    if (!reader.Read()) break;
                    // 비동기 질문은 응답을 기다리는 동안에도 작업이 계속된다.
                    return reader.ValueTextEquals("request_user_input"u8) ? Activity.Waiting : null;
                }
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        return null;
    }
}
