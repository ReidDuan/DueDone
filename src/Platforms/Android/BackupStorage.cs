// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// Android 备份文件 IO：系统 SAF 文件夹选择（ActionOpenDocumentTree/持久授权）、目录描述、JSON 写入；
// 未选目录时默认应用专属外部文档目录下 DueDone手动备份 或 DueDone自动备份；已选目录用 ContentResolver 创建 document。
// 维护要点：两个默认目录名与设置路径独立；权限失效/写入失败返回 OperationResult 不抛到 UI 外。
// ============================================================================
using System.Text;
using Android.App;
using Android.Content;
using Android.Provider;
using Android.Util;
using Microsoft.Maui.ApplicationModel;
using Rixu.Core;
using AndroidUri = Android.Net.Uri;

namespace Rixu;

/// <summary>
/// Stores monthly backups either in the app-specific external Documents folder (default, no
/// storage permission needed) or in a folder the user picked through Android's system folder
/// picker (persisted Storage Access Framework tree permission).
/// </summary>
internal static class BackupStorage
{
    internal const int FolderPickerRequestCode = 4711;
    private const string LogTag = "Rixu.Backup";
    private static TaskCompletionSource<string?>? _folderPickerTcs;

    public static async Task<string?> PickFolderAsync()
    {
        var activity = Platform.CurrentActivity;
        if (activity is null)
        {
            return null;
        }

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = Interlocked.Exchange(ref _folderPickerTcs, tcs);
        previous?.TrySetResult(null);

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var intent = new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(
                    ActivityFlags.GrantReadUriPermission
                    | ActivityFlags.GrantWriteUriPermission
                    | ActivityFlags.GrantPersistableUriPermission
                    | ActivityFlags.GrantPrefixUriPermission);
                activity.StartActivityForResult(intent, FolderPickerRequestCode);
            });
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref _folderPickerTcs, null, tcs);
            Log.Error(LogTag, "无法打开系统文件夹选择器：" + ex);
            tcs.TrySetException(new InvalidOperationException("无法打开系统文件夹选择器。", ex));
        }

        try
        {
            return await tcs.Task;
        }
        finally
        {
            Interlocked.CompareExchange(ref _folderPickerTcs, null, tcs);
        }
    }

    public static void HandleFolderPickerResult(Result resultCode, Intent? data)
    {
        var tcs = Interlocked.Exchange(ref _folderPickerTcs, null);
        if (tcs is null)
        {
            return;
        }

        if (resultCode != Result.Ok || data?.Data is null)
        {
            tcs.TrySetResult(null);
            return;
        }

        try
        {
            var uri = data.Data;
            var persistable = data.Flags & ActivityFlags.GrantPersistableUriPermission;
            var grants = persistable & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            if (grants != 0)
            {
                Android.App.Application.Context.ContentResolver?.TakePersistableUriPermission(uri, grants);
            }

            tcs.TrySetResult(uri.ToString());
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "无法获得所选文件夹的持久访问权限：" + ex.Message);
            tcs.TrySetException(new InvalidOperationException("无法保存对这个文件夹的访问权限，请重新选择一个文件夹。", ex));
        }
    }

    public static string DescribeFolder(string? folderUri, bool automatic = false)
    {
        if (string.IsNullOrWhiteSpace(folderUri))
        {
            return automatic
                ? "默认（应用专属文档目录 / DueDone自动备份）"
                : "默认（应用专属文档目录 / DueDone手动备份）";
        }

        try
        {
            var uri = AndroidUri.Parse(folderUri)!;
            var documentId = DocumentsContract.GetTreeDocumentId(uri);
            if (!string.IsNullOrEmpty(documentId))
            {
                var separator = documentId.LastIndexOf(':');
                var name = separator >= 0 ? documentId[(separator + 1)..] : documentId;
                name = AndroidUri.Decode(name) ?? name;
                if (!string.IsNullOrWhiteSpace(name) && name != "0")
                {
                    return "已选择的文件夹：" + name;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "无法解析备份文件夹名称：" + ex.Message);
        }

        return "已选择的文件夹";
    }

    public static OperationResult<string> SaveMonthlyBackup(
        Context context, string? folderUri, string fileName, string content, string defaultFolderName = "DueDone手动备份")
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            if (string.IsNullOrWhiteSpace(folderUri))
            {
                var baseDirectory = context.GetExternalFilesDir(Android.OS.Environment.DirectoryDocuments)?.AbsolutePath
                                    ?? context.FilesDir?.AbsolutePath;
                if (string.IsNullOrEmpty(baseDirectory))
                {
                    return OperationResult<string>.Fail("找不到可用的本机存储目录。");
                }

                var directory = Path.Combine(baseDirectory, defaultFolderName);
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, fileName);
                File.WriteAllBytes(path, bytes);
                return OperationResult<string>.Ok(path);
            }

            var resolver = context.ContentResolver;
            if (resolver is null)
            {
                return OperationResult<string>.Fail("系统文件服务不可用。");
            }

            var treeUri = AndroidUri.Parse(folderUri)!;
            var treeDocumentId = DocumentsContract.GetTreeDocumentId(treeUri);
            var parentDocumentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, treeDocumentId);
            if (parentDocumentUri is null)
            {
                return OperationResult<string>.Fail("无法访问所选的备份文件夹，请重新选择。");
            }

            var documentUri = DocumentsContract.CreateDocument(resolver, parentDocumentUri, "application/json", fileName);
            if (documentUri is null)
            {
                return OperationResult<string>.Fail("无法在所选文件夹中创建备份文件，请确认该文件夹允许写入。");
            }

            using var output = resolver.OpenOutputStream(documentUri);
            if (output is null)
            {
                return OperationResult<string>.Fail("无法写入备份文件。");
            }

            output.Write(bytes, 0, bytes.Length);
            output.Flush();
            return OperationResult<string>.Ok(folderUri + " · " + fileName);
        }
        catch (Java.Lang.SecurityException ex)
        {
            Log.Warn(LogTag, "备份文件夹访问权限失效：" + ex.Message);
            return OperationResult<string>.Fail("备份文件夹的访问权限已失效，请重新选择备份路径后再试。");
        }
        catch (Exception ex)
        {
            Log.Error(LogTag, "保存月度备份失败：" + ex);
            return OperationResult<string>.Fail("保存备份失败：" + ex.Message);
        }
    }
}
