// Copyright (c) 2026, Martin Bradford
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE in this folder)

namespace ScuLan101.Spectrum;

/// <summary>
/// Limits the rows, of every kind, on their way to one viewer. Without it they pile up in the network's own
/// buffers on a slow link, where they arrive seconds late and hold up the audio.
/// </summary>
/// <remarks>
/// The viewer counts the rows it has received since it connected and sends that number now and
/// then, at least every <see cref="AcknowledgeEvery"/> rows, as a little-endian uint32 in a
/// binary message.
/// </remarks>
public sealed class SpectrumFlow
{
    /// <summary>The most rows on their way: about 14 KB, and 0.3 s of both receivers at the full rate.</summary>
    public const int Window = 16;

    public const int AcknowledgeEvery = 4;

    private readonly int _window;
    private uint _sent;
    private uint _acknowledged;

    /// <param name="window">The most rows on their way. More kinds of row need more, or the full rate won't fit a distant link.</param>
    public SpectrumFlow(int window = Window)
    {
        _window = window;
    }

    /// <summary>True if there's room for these rows, which then count as sent.</summary>
    public bool TrySend(int rows)
    {
        int onTheirWay = unchecked((int)(_sent - Volatile.Read(ref _acknowledged)));
        if (onTheirWay + rows > _window)
        {
            return false;
        }

        unchecked
        {
            _sent += (uint)rows;
        }

        return true;
    }

    /// <summary>Takes the viewer's count. Can be called from another thread.</summary>
    public void Acknowledge(uint received)
    {
        Volatile.Write(ref _acknowledged, received);
    }
}
