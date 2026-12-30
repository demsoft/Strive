using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Text;
using System.Web;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Gateways;
using Strive.Infrastructure.Recording;
using Xunit;

namespace Strive.Infrastructure.Tests.Recording
{
    public class RecordingInfrastructureTests
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        private const string Secret = "0123456789abcdef0123456789abcdef";

        private class FixedTimeProvider : TimeProvider
        {
            public override DateTimeOffset GetUtcNow()
            {
                return Now;
            }
        }

        [Theory]
        [InlineData("recordings/c/r.mp4", "video/mp4", "inline")]
        [InlineData("recordings/c/r.m4a", "audio/mp4", "inline")]
        [InlineData("recordings/c/r-tracks.zip", "application/zip", "attachment; filename=\"r-tracks.zip\"")]
        public void GetResponseHeaders_ByFileType_PlayOrDownload(string key, string contentType, string disposition)
        {
            var headers = S3RecordingStorage.GetResponseHeaders(key);

            Assert.Equal(contentType, headers.ContentType);
            Assert.Equal(disposition, headers.ContentDisposition);
        }

        private class CapturingHandler : System.Net.Http.HttpMessageHandler
        {
            public string? Body { get; private set; }

            protected override async System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted);
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task Start_Rehearsal_RecorderGetsTheKindAsText()
        {
            var handler = new CapturingHandler();
            var client = new HttpRecorderClient(new System.Net.Http.HttpClient(handler),
                Options.Create(new RecorderOptions {BaseUrl = "http://recorder:3000", SharedSecret = Secret}));

            await client.Start(new RecorderStartCommand("rec1", "conf1", "token", "recordings/conf1/rec1.m4a", 60,
                RecordingKind.Rehearsal, "recordings/conf1/rec1-tracks.zip"));

            // the recorder is a Node service: it expects "rehearsal", not the number of the enum
            Assert.Contains("\"kind\":\"rehearsal\"", handler.Body);
            Assert.Contains("\"tracksStorageKey\":\"recordings/conf1/rec1-tracks.zip\"", handler.Body);
            Assert.Contains("\"maxDurationMinutes\":60", handler.Body);
        }

        private static JwtRecorderJoinTokenFactory CreateFactory(string? secret = Secret)
        {
            return new JwtRecorderJoinTokenFactory(Options.Create(new RecorderOptions {TokenSecret = secret}),
                new FixedTimeProvider());
        }

        [Fact]
        public void JoinToken_ContainsRecorderIdentityAndIsSigned()
        {
            var token = CreateFactory().Create("rec1", "conf1", TimeSpan.FromHours(1));

            var principal = new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = RecorderOptions.TokenIssuer,
                ValidAudience = RecorderOptions.TokenAudience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
                ValidateLifetime = false,
            }, out var validated);

            var jwt = (JwtSecurityToken) validated;
            Assert.Equal("recorder-rec1", jwt.Subject);
            Assert.Equal("conf1", jwt.Claims.Single(x => x.Type == JwtRecorderJoinTokenFactory.ConferenceIdClaim).Value);
            Assert.Equal("rec1", jwt.Claims.Single(x => x.Type == JwtRecorderJoinTokenFactory.RecordingIdClaim).Value);
            Assert.Equal(Now.UtcDateTime.AddHours(1), jwt.ValidTo, TimeSpan.FromSeconds(1));
            Assert.NotNull(principal);
        }

        [Fact]
        public void JoinToken_WrongSecret_IsRejected()
        {
            var token = CreateFactory().Create("rec1", "conf1", TimeSpan.FromHours(1));

            Assert.ThrowsAny<SecurityTokenException>(() => new JwtSecurityTokenHandler().ValidateToken(token,
                new TokenValidationParameters
                {
                    ValidIssuer = RecorderOptions.TokenIssuer,
                    ValidAudience = RecorderOptions.TokenAudience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret.Replace('a', 'b'))),
                    ValidateLifetime = false,
                }, out _));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("short")]
        public void JoinToken_SecretMissingOrTooShort_Throw(string? secret)
        {
            Assert.Throws<InvalidOperationException>(() =>
                CreateFactory(secret).Create("rec1", "conf1", TimeSpan.FromHours(1)));
        }

        [Fact]
        public void ParticipantId_CannotBeConfusedWithUserIds()
        {
            Assert.Equal("recorder-rec1", JwtRecorderJoinTokenFactory.ParticipantId("rec1"));
        }

        [Fact]
        public void PlaybackUrl_IsSignedExpiringAndPointsToTheBucket()
        {
            using var storage = new S3RecordingStorage(Options.Create(new RecordingStorageOptions
            {
                ServiceUrl = "https://account.r2.cloudflarestorage.com",
                Bucket = "strive-recordings",
                AccessKeyId = "key",
                SecretAccessKey = "secret",
            }));

            var url = storage.GetPlaybackUrl("recordings/conf1/rec1.mp4", TimeSpan.FromMinutes(30));

            Assert.Equal("account.r2.cloudflarestorage.com", url.Host.Replace("strive-recordings.", ""));
            Assert.Contains("recordings/conf1/rec1.mp4", url.AbsolutePath);
            var query = HttpUtility.ParseQueryString(url.Query);
            Assert.Equal("1800", query["X-Amz-Expires"]);
            Assert.False(string.IsNullOrEmpty(query["X-Amz-Signature"]));
            Assert.Equal("video/mp4", query["response-content-type"]);
        }

        [Fact]
        public void ApplicationStorage_OwnBucketWithSharedKeys_AndOwnAccount()
        {
            using var storage = new S3RecordingStorage(Options.Create(new RecordingStorageOptions
            {
                ServiceUrl = "https://account.r2.cloudflarestorage.com",
                Bucket = "strive-recordings",
                AccessKeyId = "key",
                SecretAccessKey = "secret",
                Applications =
                    "{\"HRM\":{\"bucket\":\"goshrm-recordings\"}," +
                    "\"rms\":{\"bucket\":\"gosrms\",\"endpoint\":\"https://other.r2.cloudflarestorage.com\",\"accessKeyId\":\"rms-key\",\"secretAccessKey\":\"rms-secret\"}}",
            }));

            Assert.Equal("hrm", storage.StoreFor("hrm"));
            Assert.Equal("rms", storage.StoreFor("RMS"));
            Assert.Null(storage.StoreFor("unknown"));
            Assert.Null(storage.StoreFor(null));

            var hrm = storage.For("hrm").GetPlaybackUrl("recordings/conf1/rec1.mp4", TimeSpan.FromMinutes(5));
            Assert.Equal("goshrm-recordings.account.r2.cloudflarestorage.com", hrm.Host);
            Assert.Contains("Credential=key", Uri.UnescapeDataString(hrm.Query));

            var rms = storage.For("rms").GetPlaybackUrl("recordings/conf1/rec1.mp4", TimeSpan.FromMinutes(5));
            Assert.Equal("gosrms.other.r2.cloudflarestorage.com", rms.Host);
            Assert.Contains("Credential=rms-key", Uri.UnescapeDataString(rms.Query));

            // the default storage is untouched
            var own = storage.GetPlaybackUrl("recordings/conf1/rec1.mp4", TimeSpan.FromMinutes(5));
            Assert.Equal("strive-recordings.account.r2.cloudflarestorage.com", own.Host);

            // a recording is never looked for in another application's storage
            Assert.Throws<InvalidOperationException>(() => storage.For("gone"));
        }

        [Fact]
        public void DownloadUrl_SavesUnderASafeName()
        {
            using var storage = new S3RecordingStorage(Options.Create(new RecordingStorageOptions
            {
                ServiceUrl = "https://account.r2.cloudflarestorage.com", Bucket = "b", AccessKeyId = "key", SecretAccessKey = "secret",
            }));

            var url = storage.GetDownloadUrl("recordings/conf1/rec1.mp4", TimeSpan.FromMinutes(5), "Sam \"White\"\r\n/../x 2026-12-30");
            var disposition = HttpUtility.ParseQueryString(url.Query)["response-content-disposition"];

            Assert.Equal("attachment; filename=\"Sam White .. x 2026-12-30.mp4\"", disposition);
            Assert.Equal("Recording.mp4", S3RecordingStorage.SafeFileName(null, "a/b.mp4"));
        }

        [Fact]
        public void ApplicationStorage_Mistakes_StopAtStart()
        {
            Assert.Throws<InvalidOperationException>(() => S3RecordingStorage.ParseApplications("not json"));
            Assert.Throws<InvalidOperationException>(() =>
                S3RecordingStorage.ParseApplications("{\"hrm\":{\"bucket\":\"b\",\"accessKeyId\":\"only\"}}"));
            Assert.Throws<InvalidOperationException>(() => S3RecordingStorage.ParseApplications("{\"../x\":{}}"));
            Assert.Empty(S3RecordingStorage.ParseApplications(" "));
        }

        [Fact]
        public void Storage_NotConfigured_DoesNotFailUntilUsed()
        {
            using var storage = new S3RecordingStorage(Options.Create(new RecordingStorageOptions()));

            Assert.NotNull(storage);
        }
    }
}
