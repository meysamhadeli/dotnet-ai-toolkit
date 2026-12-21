| Field | Value |
| --- | --- |
| name | file-io |
| description | File and stream I/O in .NET 10+: File, FileInfo, Path, Directory, FileStream options, RandomAccess, async and cancellation, StreamReader and StreamWriter, buffering, atomic writes with temporary files, file locking, and safe path handling against traversal. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.IO (shared framework), xunit |
| source | Microsoft Learn - file and stream I/O, FileStream, RandomAccess, Path security guidance; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# File I/O

## Overview

File I/O is slow, fails for reasons outside your control (locks, missing directories, full disks), and is a common path-traversal target. Use the async APIs with cancellation, release handles deterministically, write atomically where readers may see partial files, and validate every path that comes from outside the process.

## Decision Guide

| Need | Use |
| --- | --- |
| Read or write a small text file | `File.ReadAllTextAsync` and `File.WriteAllTextAsync` |
| Stream a large file | `FileStream` plus `StreamReader` or `PipeReader` |
| Random access by offset | `RandomAccess` with a `SafeFileHandle` |
| Replace a file without readers seeing partial data | Write a temp file, then `File.Move(..., overwrite: true)` |
| Work with many files in a folder | `Directory.EnumerateFiles` (lazy) |
| Reuse a path string | `Path.Combine` plus validation |
| Need file metadata several times | `FileInfo` once |
| Watch changes | `FileSystemWatcher` with a debounce |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Async read text | `await File.ReadAllTextAsync(path, ct)` | Cancellable |
| Async write bytes | `await File.WriteAllBytesAsync(path, bytes, ct)` | |
| Stream with options | `new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous \| FileOptions.SequentialScan)` | |
| Handle | `File.OpenHandle(path, ...)` | Returns `SafeFileHandle` |
| Atomic replace | `File.Move(tmp, dest, overwrite: true)` | Same volume |
| Enumerate lazily | `Directory.EnumerateFiles(dir, "*.csv")` | Avoid `GetFiles` on huge folders |

## Reading and Writing

```csharp
// Small files: simple APIs
string text = await File.ReadAllTextAsync(path, ct);
await File.WriteAllTextAsync(path, text, ct);

// Large files: stream, do not load everything
await using var stream = new FileStream(
    path,
    FileMode.Open,
    FileAccess.Read,
    FileShare.Read,
    bufferSize: 81920,
    FileOptions.Asynchronous | FileOptions.SequentialScan);

using var reader = new StreamReader(stream);
while (await reader.ReadLineAsync(ct) is { } line)
{
    Process(line);
}
```

Use `FileOptions.Asynchronous` on `FileStream` for real async I/O on Windows. Pass `ct` into every async call so a shutdown can stop work.

## Atomic Writes

A reader that opens the file mid-write sees a partial result. Write to a temporary file in the same directory, flush, then move.

```csharp
public static async Task WriteAtomicAsync(string path, string content, CancellationToken ct)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(path))
        ?? throw new ArgumentException("Path must include a directory", nameof(path));
    Directory.CreateDirectory(directory);

    var temp = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
    try
    {
        await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        await using (var writer = new StreamWriter(stream))
        {
            await writer.WriteAsync(content.AsMemory(), ct);
            await writer.FlushAsync(ct);
        }

        File.Move(temp, path, overwrite: true);
    }
    finally
    {
        if (File.Exists(temp)) File.Delete(temp);
    }
}
```

The temp file lives in the destination directory so `File.Move` is an atomic rename on the same volume. `WriteThrough` asks the OS to flush to disk; it costs throughput, so use it only where durability matters.

## Random Access with RandomAccess

```csharp
using Microsoft.Win32.SafeHandles;

using SafeFileHandle handle = File.OpenHandle(
    path,
    FileMode.Open,
    FileAccess.Read,
    FileShare.Read,
    FileOptions.Asynchronous);

byte[] buffer = new byte[4096];
int read = await RandomAccess.ReadAsync(handle, buffer, fileOffset: 8192, ct);
```

`RandomAccess` takes an explicit offset and does not move a shared file position, which makes it safe for concurrent reads from one handle.

## Paths and Safety

```csharp
public static string ResolveUnder(string root, string relativePath)
{
    var fullRoot = Path.GetFullPath(root);
    var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));

    if (!fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new UnauthorizedAccessException("Path escapes the allowed directory");

    return fullPath;
}
```

Rules:

- Never concatenate user input into a path with `+` or `$"{root}/{name}"`.
- `Path.Combine` discards earlier parts when a later part is rooted (`/etc/passwd`). Always check the result.
- Normalize with `Path.GetFullPath` before comparing.
- Reject file names with invalid characters: `Path.GetInvalidFileNameChars()`.
- Use a fixed upload directory and generated names (GUIDs), and store the original name as metadata.

## Directories and Enumeration

```csharp
foreach (var file in Directory.EnumerateFiles(inbox, "*.csv", SearchOption.TopDirectoryOnly))
{
    if (new FileInfo(file).Length > 50 * 1024 * 1024) continue;   // skip huge inputs
    await ProcessAsync(file, ct);
}
```

`EnumerateFiles` is lazy and does not allocate an array of all names. Do not delete or move files in the same enumeration you are walking; collect first or process into a queue.

## Locks and Sharing

| Share mode | Meaning |
| --- | --- |
| `FileShare.None` | No other process may open the file |
| `FileShare.Read` | Others may read |
| `FileShare.ReadWrite` | Others may read and write |

Opening with the default share can fail when another process has the file open. Catch `IOException` with a specific HRESULT or retry with a bounded backoff; do not retry forever.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: reads a multi-gigabyte file into memory
var all = File.ReadAllText(hugePath);

// ✅ CORRECT: stream line by line
using var reader = new StreamReader(hugePath);
while (await reader.ReadLineAsync(ct) is { } line) Process(line);

// ❌ WRONG: writes directly; readers see partial content
await File.WriteAllTextAsync(dest, json, ct);

// ✅ CORRECT: temp file then move
await WriteAtomicAsync(dest, json, ct);

// ❌ WRONG: path built from user input
var path = Path.Combine("/data/uploads", request.FileName);

// ✅ CORRECT: generated name under a fixed root, validated
var path = ResolveUnder("/data/uploads", $"{Guid.NewGuid():N}.bin");

// ❌ WRONG: handle never closed on exception
var stream = new FileStream(path, FileMode.Open);
var data = ReadAll(stream);

// ✅ CORRECT: using declaration
using var stream = new FileStream(path, FileMode.Open);
var data = ReadAll(stream);

// ❌ WRONG: File.Exists check then open (race)
if (File.Exists(path)) { var t = File.ReadAllText(path); }

// ✅ CORRECT: try the operation and handle FileNotFoundException
try { var t = await File.ReadAllTextAsync(path, ct); }
catch (FileNotFoundException) { }
```

## Agent Gotchas

1. Agents use synchronous `File.ReadAllText` in async endpoints.
2. Agents write files in place where a reader may see partial output.
3. Agents build paths by string concatenation and skip traversal checks.
4. Agents forget `Path.Combine` drops the root when the second argument is rooted.
5. Agents check `File.Exists` before opening, creating a race.
6. Agents load whole files for CSV or log processing.
7. Agents retry file locks in an unbounded loop.

## Prerequisites

- .NET 10+ SDK with C# 14++
- Write temp files on the same volume as the destination to keep the move atomic

## Knowledge Sources

Paraphrased from Microsoft Learn: "File and stream I/O", "FileStream class", "RandomAccess class", and "Path class". Durability guarantees of `WriteThrough` and `File.Move` depend on the file system; verify on your target.

## Related Skills

- [resources-and-disposal](resources-and-disposal.md) - Handle lifetime and `using`
- [async-programming](async-programming.md) - Cancellation and async streams
- [globalization](globalization.md) - Culture-neutral file formats
- [exceptions](exceptions.md) - Handling `IOException` and `FileNotFoundException`

## References

- [Microsoft Learn: File and stream I/O](https://learn.microsoft.com/dotnet/standard/io/)
- [Microsoft Learn: FileStream class](https://learn.microsoft.com/dotnet/api/system.io.filestream)
- [Microsoft Learn: RandomAccess class](https://learn.microsoft.com/dotnet/api/system.io.randomaccess)
