using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using Strive.Core.Services.Recording.Gateways;

namespace Strive.Infrastructure.Recording
{
    /// <summary>
    ///     The default storage, and the storages of the applications that keep their recordings apart.
    /// </summary>
    public class S3RecordingStorage : IRecordingStorage, IDisposable
    {
        private static readonly Regex Name = new("^[a-z0-9][a-z0-9_-]{0,39}$", RegexOptions.Compiled);

        private readonly Store _default;
        private readonly Dictionary<string, Store> _applications = new(StringComparer.Ordinal);

        public S3RecordingStorage(IOptions<RecordingStorageOptions> options)
        {
            var value = options.Value;
            _default = new Store(value);

            foreach (var (name, own) in ParseApplications(value.Applications))
                _applications[name] = new Store(new RecordingStorageOptions
                {
                    ServiceUrl = own.Endpoint ?? value.ServiceUrl,
                    // an application with its own endpoint is played from it, not from the default's public address
                    PublicServiceUrl = own.PublicEndpoint ?? (own.Endpoint == null ? value.PublicServiceUrl : null),
                    Bucket = own.Bucket ?? value.Bucket,
                    AccessKeyId = own.AccessKeyId ?? value.AccessKeyId,
                    SecretAccessKey = own.SecretAccessKey ?? value.SecretAccessKey,
                    Region = own.Region ?? value.Region,
                    ForcePathStyle = own.ForcePathStyle ?? value.ForcePathStyle,
                });
        }

        public class ApplicationStorage
        {
            public string? Endpoint { get; set; }
            public string? PublicEndpoint { get; set; }
            public string? Bucket { get; set; }
            public string? AccessKeyId { get; set; }
            public string? SecretAccessKey { get; set; }
            public string? Region { get; set; }
            public bool? ForcePathStyle { get; set; }
        }

        /// <summary>
        ///     A mistake here stops the server at once rather than sending a recording to the wrong place later.
        /// </summary>
        public static IReadOnlyDictionary<string, ApplicationStorage> ParseApplications(string? json)
        {
            var result = new Dictionary<string, ApplicationStorage>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(json)) return result;

            Dictionary<string, ApplicationStorage>? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<Dictionary<string, ApplicationStorage>>(json,
                    new JsonSerializerOptions {PropertyNameCaseInsensitive = true});
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("Recording:Storage:Applications must be a JSON object.");
            }

            foreach (var (key, own) in parsed ?? new Dictionary<string, ApplicationStorage>())
            {
                var name = key.ToLowerInvariant();
                if (!Name.IsMatch(name) || own == null)
                    throw new InvalidOperationException(
                        $"Recording:Storage:Applications: \"{key}\" is not a valid application.");
                if (string.IsNullOrEmpty(own.AccessKeyId) != string.IsNullOrEmpty(own.SecretAccessKey))
                    throw new InvalidOperationException(
                        $"Recording:Storage:Applications: \"{key}\" needs both accessKeyId and secretAccessKey, or neither.");
                result[name] = own;
            }

            return result;
        }

        public string? StoreFor(string? application)
        {
            var name = application?.ToLowerInvariant();
            return name != null && _applications.ContainsKey(name) ? name : null;
        }

        public IRecordingStorage For(string store)
        {
            if (_applications.TryGetValue(store, out var found)) return found;
            throw new InvalidOperationException($"The recording storage \"{store}\" is not set up.");
        }

        public Uri GetPlaybackUrl(string storageKey, TimeSpan validFor) => _default.GetPlaybackUrl(storageKey, validFor);

        public Uri GetDownloadUrl(string storageKey, TimeSpan validFor, string fileName) =>
            _default.GetDownloadUrl(storageKey, validFor, fileName);

        public Task Delete(string storageKey, CancellationToken cancellationToken = default) =>
            _default.Delete(storageKey, cancellationToken);

        public Task<bool> Exists(string storageKey, CancellationToken cancellationToken = default) =>
            _default.Exists(storageKey, cancellationToken);

        /// <summary>
        ///     Videos and mixes are played in the browser, the archive with the tracks is downloaded
        /// </summary>
        public static ResponseHeaderOverrides GetResponseHeaders(string storageKey)
        {
            if (storageKey.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new ResponseHeaderOverrides
                {
                    ContentType = "application/zip",
                    ContentDisposition = $"attachment; filename=\"{System.IO.Path.GetFileName(storageKey)}\"",
                };

            return new ResponseHeaderOverrides
            {
                ContentType = storageKey.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
                    ? "audio/mp4"
                    : "video/mp4",
                ContentDisposition = "inline",
            };
        }

        /// <summary>
        ///     Letters, digits, spaces and a few marks only: the name travels in a header. Keeps the file's own ending.
        /// </summary>
        public static string SafeFileName(string? name, string storageKey)
        {
            var extension = System.IO.Path.GetExtension(storageKey);
            var clean = Regex.Replace(name ?? "", @"[^A-Za-z0-9 ._()-]+", " ").Trim(' ', '.');
            clean = Regex.Replace(clean, @"\s+", " ");
            if (clean.Length > 80) clean = clean.Substring(0, 80).Trim();
            if (clean.Length == 0) clean = "Recording";
            return clean.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? clean : clean + extension;
        }

        public void Dispose()
        {
            _default.Dispose();
            foreach (var store in _applications.Values) store.Dispose();
        }

        /// <summary>One bucket with the keys that open it.</summary>
        private sealed class Store : IRecordingStorage, IDisposable
        {
            private readonly Lazy<AmazonS3Client> _lazyClient;
            private readonly Lazy<AmazonS3Client> _lazyPublicClient;
            private readonly string _bucket;

            private AmazonS3Client Client => _lazyClient.Value;

            public Store(RecordingStorageOptions value)
            {
                _bucket = value.Bucket;

                AmazonS3Client CreateClient(string? serviceUrl)
                {
                    var config = new AmazonS3Config
                    {
                        ServiceURL = serviceUrl,
                        AuthenticationRegion = value.Region,
                        ForcePathStyle = value.ForcePathStyle,
                    };
                    return new AmazonS3Client(value.AccessKeyId, value.SecretAccessKey, config);
                }

                // created on first use, the storage is not configured if recording is switched off
                _lazyClient = new Lazy<AmazonS3Client>(() => CreateClient(value.ServiceUrl));

                // playback links are opened by browsers, which may reach the storage under another address than the
                // server does (the local storage of the development setup: http://storage:9000 in the docker network,
                // http://localhost:9000 for the browser)
                _lazyPublicClient = string.IsNullOrEmpty(value.PublicServiceUrl) ||
                                    value.PublicServiceUrl == value.ServiceUrl
                    ? _lazyClient
                    : new Lazy<AmazonS3Client>(() => CreateClient(value.PublicServiceUrl));
            }

            public Uri GetPlaybackUrl(string storageKey, TimeSpan validFor)
            {
                var url = _lazyPublicClient.Value.GetPreSignedURL(new GetPreSignedUrlRequest
                {
                    BucketName = _bucket,
                    Key = storageKey,
                    Verb = HttpVerb.GET,
                    Expires = DateTime.UtcNow.Add(validFor),
                    ResponseHeaderOverrides = GetResponseHeaders(storageKey),
                });

                return new Uri(url);
            }

            public Uri GetDownloadUrl(string storageKey, TimeSpan validFor, string fileName)
            {
                var headers = GetResponseHeaders(storageKey);
                headers.ContentDisposition = $"attachment; filename=\"{SafeFileName(fileName, storageKey)}\"";
                return new Uri(_lazyPublicClient.Value.GetPreSignedURL(new GetPreSignedUrlRequest
                {
                    BucketName = _bucket,
                    Key = storageKey,
                    Verb = HttpVerb.GET,
                    Expires = DateTime.UtcNow.Add(validFor),
                    ResponseHeaderOverrides = headers,
                }));
            }

            public async Task Delete(string storageKey, CancellationToken cancellationToken = default)
            {
                // deleting a key that does not exist is not an error in S3
                await Client.DeleteObjectAsync(_bucket, storageKey, cancellationToken);
            }

            public async Task<bool> Exists(string storageKey, CancellationToken cancellationToken = default)
            {
                try
                {
                    await Client.GetObjectMetadataAsync(_bucket, storageKey, cancellationToken);
                    return true;
                }
                catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
                {
                    return false;
                }
            }

            public string? StoreFor(string? application) => null;

            public IRecordingStorage For(string store) =>
                throw new InvalidOperationException("A named storage has no storages of its own.");

            public void Dispose()
            {
                if (_lazyClient.IsValueCreated) Client.Dispose();
                if (_lazyPublicClient != _lazyClient && _lazyPublicClient.IsValueCreated)
                    _lazyPublicClient.Value.Dispose();
            }
        }
    }
}
