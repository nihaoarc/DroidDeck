using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

internal sealed partial class ViewerRelay
{
    volatile bool keyboardReady;
    readonly Queue<byte[]> typing = new Queue<byte[]>();
    readonly Dictionary<string, long> pasteEchoes = new Dictionary<string, long>();
    bool writingKeys;
    int queuedBytes;
    long nextPaste;

    // The keyboard already belongs to this viewer. Wait for its UHID_CREATE
    // before sending anything, and preserve order even during a video reset.
    internal bool SendKeyboard(byte[] batch)
    {
        if (batch == null || batch.Length == 0) return false;
        lock (typing)
        {
            if (!Connected || !keyboardReady || typing.Count >= 256 ||
                queuedBytes + batch.Length > 2 * ControlFrames.MaxSize) return false;
            typing.Enqueue(batch);
            queuedBytes += batch.Length;
            if (writingKeys) return true;
            writingKeys = true;
        }
        ThreadPool.QueueUserWorkItem(delegate {
            try { WriteKeyboard(); }
            catch (IOException) { Dispose(); }
            catch (ObjectDisposedException) { }
        });
        return true;
    }

    internal void CancelTyping()
    {
        lock (typing)
        {
            typing.Clear();
            queuedBytes = 0;
        }
    }

    void WriteKeyboard()
    {
        while (true)
        {
            byte[] batch;
            lock (typing)
            {
                if (typing.Count == 0 || !Connected || !keyboardReady)
                {
                    CancelTyping();
                    writingKeys = false;
                    return;
                }
                batch = typing.Peek();
            }
            // Android handles Ctrl+V asynchronously. Allow the previous
            // paste to consume its text before replacing that clipboard.
            int delay = (int)Math.Max(0, nextPaste - Now);
            if (delay > 0) Thread.Sleep(delay);
            lock (writeGate)
            {
                lock (typing)
                {
                    if (typing.Count == 0 || typing.Peek() != batch || !Connected || !keyboardReady) continue;
                    typing.Dequeue();
                    queuedBytes -= batch.Length;
                }
                if (batch[0] == 9)
                {
                    if (SyncClipboard)
                    {
                        int n = ControlFrames.NextSize(batch, 0, batch.Length);
                        RememberPaste(batch, 14, n - 14);
                    }
                    nextPaste = Now + 100;
                }
                control.Write(batch, 0, batch.Length);
            }
        }
    }

    // Some Android clipboard providers notify listeners after setPrimaryClip
    // returns. Do not replace the PC clipboard with an IME commit.
    static string DigestText(byte[] data, int offset, int size)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(data, offset, size));
    }
    void RememberPaste(byte[] data, int offset, int size)
    {
        lock (pasteEchoes)
        {
            if (pasteEchoes.Count >= 32) pasteEchoes.Clear();
            pasteEchoes[DigestText(data, offset, size)] = Now + 2000;
        }
    }
    internal bool IsTypingEcho(string text)
    {
        lock (pasteEchoes)
        {
            if (pasteEchoes.Count == 0) return false;
            long until;
            byte[] data = System.Text.Encoding.UTF8.GetBytes(text);
            return pasteEchoes.TryGetValue(DigestText(data, 0, data.Length), out until) && Now <= until;
        }
    }
}
