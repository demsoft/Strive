using System;
using System.Threading;
using System.Threading.Tasks;

namespace Strive.Core.Services.Recording.Gateways
{
    /// <summary>
    ///     The place where finished recordings are stored. The recorder uploads the file itself, the server only hands out
    ///     links and deletes files. Implementation: S3 compatible stores (Cloudflare R2, AWS S3).
    /// </summary>
    public interface IRecordingStorage
    {
        /// <summary>
        ///     A temporary link that plays the file in a browser (with seeking)
        /// </summary>
        Uri GetPlaybackUrl(string storageKey, TimeSpan validFor);

        /// <summary>
        ///     A temporary link that saves the file on the person's device under that name, instead of playing it
        /// </summary>
        Uri GetDownloadUrl(string storageKey, TimeSpan validFor, string fileName);

        Task Delete(string storageKey, CancellationToken cancellationToken = default);

        Task<bool> Exists(string storageKey, CancellationToken cancellationToken = default);

        /// <summary>
        ///     The name of the storage an application keeps its own recordings in (its own bucket, with the shared keys
        ///     or keys of its own), or null if it has none and uses the default storage. Stored with the recording.
        /// </summary>
        string? StoreFor(string? application);

        /// <summary>
        ///     The storage with that name, as <see cref="StoreFor" /> returned it when the recording was made. Throws if
        ///     it is no longer set up: a recording is never looked for in another application's storage.
        /// </summary>
        IRecordingStorage For(string store);
    }
}
