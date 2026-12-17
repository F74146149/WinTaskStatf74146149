
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TaskbarStatus.Services;

/// <summary>One snapshot of what is playing. Title == null means no media.</summary>
public sealed record MediaReadings
{
    public string? Title, Artist, AppId;
    public bool IsPlaying, CanPrevious, CanPlayPause, CanNext;
    /// <summary>Encoded image bytes of the album art; null when the player provides none.</summary>
    public byte[]? Cover;
}

public sealed class MediaSessionService
{
    // Players often publish the new title before the new art, so re-read a few times after a track change.
    private const int CoverReads = 3;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private (string?, string?, string?) _coverTrack;
    private int _coverReadsLeft;
    private byte[]? _cover;

    public MediaReadings Latest { get; private set; } = new();

    public void Start(TimeSpan interval)
    {
        Task.Run(async () =>
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            while (true)
            {
                try { Latest = await ReadSessionAsync(); }
                catch { Latest = new(); }   // the player closed while we were reading it
                await Task.Delay(interval);
            }
        });
    }

    private async Task<MediaReadings> ReadSessionAsync()
    {
        var session = _manager?.GetCurrentSession();
        if (session is null) return new();

        //media info
        var song = await session.TryGetMediaPropertiesAsync();
        //play controls
        var playback = session.GetPlaybackInfo();

        bool _isplaying = playback.PlaybackStatus ==
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        
        var track = (session.SourceAppUserModelId, song.Title, song.Artist);
        if (track != _coverTrack)
        {
            _coverTrack = track;
            _coverReadsLeft = CoverReads;
            _cover = null;
        }
        if (_coverReadsLeft > 0)
        {
            _coverReadsLeft--;
            var cover = await ReadCoverAsync(song.Thumbnail);
            // keep the same array when nothing changed, so the UI can compare by reference
            if (cover is not null && (_cover is null || !cover.AsSpan().SequenceEqual(_cover))) _cover = cover;
        }

        return new MediaReadings
        {
            Title = song.Title,
            Artist = song.Artist,
            
            AppId = session.SourceAppUserModelId,
            
            Cover = _cover,
            IsPlaying = _isplaying,
            CanPrevious = playback.Controls.IsPreviousEnabled,
            CanPlayPause = playback.Controls.IsPlayPauseToggleEnabled,
            CanNext = playback.Controls.IsNextEnabled,
        };
    }

    private static async Task<byte[]?> ReadCoverAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail is null) return null;
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(buffer);
            return buffer.Length > 0 ? buffer.ToArray() : null;
        }
        catch { return null; } // art is optional; the title must still show
    }

    public async Task PreviousAsync()  
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TrySkipPreviousAsync(); 
    }

    public async Task PlayPauseAsync() 
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TryTogglePlayPauseAsync(); 
    }

    public async Task NextAsync()
    { 
        var session = _manager?.GetCurrentSession();
        if (session is not null) await session.TrySkipNextAsync(); 
    }
}