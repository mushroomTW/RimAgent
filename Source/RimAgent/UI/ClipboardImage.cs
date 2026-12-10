using System;
using System.Runtime.InteropServices;
using RimAgent.Game;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RimAgent.UI;

/// <summary>Unity IMGUI 只能貼文字，因此以 Win32 API 讀剪貼簿圖片；只能在主線程呼叫。</summary>
internal static partial class ClipboardImage
{
    private const uint CfUnicodeText = 13;
    private const uint CfDib = 8;

    // 使用 LibraryImport 在編譯期產生 P/Invoke 封送處理程式碼，取代 DllImport（SYSLIB1054）。
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(IntPtr owner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr GetClipboardData(uint format);

    // format 傳入 Win32 寬字元（UTF-16），對應原本 CharSet = CharSet.Unicode。
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GlobalLock(IntPtr memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(IntPtr memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial UIntPtr GlobalSize(IntPtr memory);

    private static bool IsWindows =>
        Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;

    /// <summary>
    /// 剪貼簿有圖片且沒有文字時讀出並轉成 JPEG；有文字時交給輸入框照常貼上。
    /// </summary>
    /// <returns>JPEG 位元組；沒有可用的圖片或非 Windows 時回傳空陣列。</returns>
    public static byte[] TryRead()
    {
        if (!IsWindows) return [];
        try
        {
            if (IsClipboardFormatAvailable(CfUnicodeText)) return [];
            uint png = RegisterClipboardFormat("PNG");
            bool hasPng = png != 0 && IsClipboardFormatAvailable(png);
            if (!hasPng && !IsClipboardFormatAvailable(CfDib)) return [];
            if (!OpenClipboard(IntPtr.Zero)) return [];
            byte[] data;
            try
            {
                data = ReadFormat(hasPng ? png : CfDib);
            }
            finally
            {
                CloseClipboard();
            }
            if (data == null) return [];
            return hasPng ? ModelImageEncoder.FromEncoded(data) : FromDib(data);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    private const ulong MaxClipboardBytes = 256UL * 1024 * 1024;

    private static byte[] ReadFormat(uint format)
    {
        IntPtr handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return [];
        IntPtr pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero) return [];
        try
        {
            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0 || size > MaxClipboardBytes) return [];
            var data = new byte[(int)size];
            Marshal.Copy(pointer, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    internal static byte[] FromDib(byte[] dib)
    {
        if (!DibDecoder.TryDecode(dib, out int width, out int height, out byte[]? rgba)) return [];
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
        try
        {
            texture.LoadRawTextureData(rgba);
            texture.Apply();
            return ModelImageEncoder.FromTexture(texture);
        }
        finally
        {
            Object.Destroy(texture);
        }
    }
}
