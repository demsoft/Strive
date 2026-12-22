using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Strive.Hrm
{
    public sealed class HrmMeetingOptions
    {
        public bool Enabled { get; set; }
        public string ServiceSecret { get; set; } = "";
        public string SessionSecret { get; set; } = "";
        public string PortalOrigin { get; set; } = "";
        public string MeetingOrigin { get; set; } = "";
        public string CandidatePortalOrigin { get; set; } = "";
        public MeetingPartner[] Partners { get; set; } = Array.Empty<MeetingPartner>();
    }

    /// <summary>
    /// Another application that embeds meetings the way HRM does. It has its own credential and portal, and can only
    /// reach meetings it created. An entry that is not completely configured is ignored.
    /// </summary>
    public sealed class MeetingPartner
    {
        public string Key { get; set; } = "";
        /// <summary>Shown to participants, for example "Open this meeting from {Name} again."</summary>
        public string Name { get; set; } = "";
        public string ServiceSecret { get; set; } = "";
        public string PortalOrigin { get; set; } = "";
        /// <summary>
        /// Optional https address of the partner's logo. Its meetings show it, with <see cref="Name"/>, where other
        /// meetings show the GOS Meet logo.
        /// </summary>
        public string LogoUrl { get; set; } = "";
    }

    // Production handoffs use atomic MongoDB redemption; the in-memory constructor is for isolated tests.
    public sealed class HrmMeetingBridge
    {
        public const string Scheme = "HrmMeeting";
        public const string Issuer = "goshrm-scheduled-meeting";
        public const string Audience = "gos-meet-hrm";
        public const string RoomClaim = "hrm_meeting_room";
        private readonly HrmMeetingOptions options;
        private readonly ConcurrentDictionary<string, Ticket> tickets = new();
        private sealed record Ticket(string Organization, string Room, string Subject, string Name, DateTimeOffset ValidUntil, DateTimeOffset RedeemUntil, string ParentOrigin);
        private readonly IMongoCollection<BsonDocument>? sharedTickets;
        public HrmMeetingBridge(HrmMeetingOptions options, IMongoCollection<BsonDocument>? sharedTickets = null)
        {
            this.options = options;
            this.sharedTickets = sharedTickets;
            sharedTickets?.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("redeemUntil"), new CreateIndexOptions { ExpireAfter = TimeSpan.Zero }));
        }
        private static string TicketHash(string ticket) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
        private void SaveTicket(string ticket, Ticket value)
        {
            if (sharedTickets == null) { tickets[ticket] = value; return; }
            sharedTickets.InsertOne(new BsonDocument {
                { "_id", TicketHash(ticket) }, { "organization", value.Organization }, { "room", value.Room },
                { "subject", value.Subject }, { "name", value.Name }, { "parentOrigin", value.ParentOrigin },
                { "validUntil", value.ValidUntil.UtcDateTime }, { "redeemUntil", value.RedeemUntil.UtcDateTime }
            });
        }
        private bool TakeTicket(string ticket, string room, out Ticket? value)
        {
            if (sharedTickets == null) return tickets.TryRemove(ticket, out value);
            var document = sharedTickets.FindOneAndDelete(new BsonDocument { { "_id", TicketHash(ticket) }, { "room", room } });
            value = document == null ? null : new Ticket(document["organization"].AsString, document["room"].AsString,
                document["subject"].AsString, document["name"].AsString, document["validUntil"].ToUniversalTime(),
                document["redeemUntil"].ToUniversalTime(), document["parentOrigin"].AsString);
            return value != null;
        }
        public bool Ready => options.Enabled && options.ServiceSecret.Length >= 48 && options.SessionSecret.Length >= 48 &&
            SecureOrigin(options.PortalOrigin) && SecureOrigin(options.MeetingOrigin) &&
            (string.IsNullOrEmpty(options.CandidatePortalOrigin) || SecureOrigin(options.CandidatePortalOrigin));
        /// <summary>Null for an unknown credential, otherwise who is calling. An empty key means HRM.</summary>
        public string? Caller(string? provided) => IsService(provided) ? "" : provided == null ? null : Partners.FirstOrDefault(p => Same(provided, p.ServiceSecret))?.Key;
        public MeetingPartner? Partner(string? key) => string.IsNullOrEmpty(key) ? null : Partners.FirstOrDefault(p => p.Key == key);
        private IEnumerable<MeetingPartner> Partners => Ready ? options.Partners.Where(p => !string.IsNullOrWhiteSpace(p.Key) && !string.IsNullOrWhiteSpace(p.Name) &&
            p.ServiceSecret.Length >= 48 && !Same(p.ServiceSecret, options.ServiceSecret) && SecureOrigin(p.PortalOrigin)) : Enumerable.Empty<MeetingPartner>();
        /// <summary>The portal participants of this meeting come from. Null when its partner is not (or no longer) configured.</summary>
        public string? Portal(string? partner) => string.IsNullOrEmpty(partner) ? options.PortalOrigin : Partner(partner)?.PortalOrigin;
        public string PortalName(string? partner) => Partner(partner)?.Name ?? "HRM";
        /// <summary>The partner's logo, only when it is an https address; otherwise null and the GOS Meet logo stays.</summary>
        public string? PortalLogo(string? partner) => Partner(partner)?.LogoUrl is { Length: > 0 } url &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 ? url : null;
        public bool AllowsParent(string value, string? partner) => string.IsNullOrEmpty(partner) ? AllowsParent(value) : value == Partner(partner)?.PortalOrigin;
        public bool AllowsParent(string value) => Ready && (value == options.PortalOrigin ||
            (!string.IsNullOrEmpty(options.CandidatePortalOrigin) && value == options.CandidatePortalOrigin));
        private static bool SecureOrigin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme == "https" && uri.GetLeftPart(UriPartial.Authority) == value && uri.UserInfo.Length == 0;
        public bool IsService(string? provided) => Ready && provided != null && Same(provided, options.ServiceSecret);
        private static bool Same(string a, string b) =>
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
        public string ConferenceId(string organization, string externalId, string? partner = null)
        {
            if (!Ready) throw new InvalidOperationException("GOS Meet integration is not configured.");
            var secret = string.IsNullOrEmpty(partner) ? options.ServiceSecret
                : Partner(partner)?.ServiceSecret ?? throw new InvalidOperationException("This partner is not configured.");
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            return "hrm-" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(organization + "\0" + externalId))).ToLowerInvariant()[..32];
        }
        public static string ParticipantId(string organization, string employee) => "hrm-" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(organization + "\0" + employee))).ToLowerInvariant();
        public string Issue(string organization, string room, string employee, string name, DateTimeOffset expires, DateTimeOffset now, string? parentOrigin = null, string? partner = null)
        {
            parentOrigin ??= Portal(partner) ?? "";
            if (!AllowsParent(parentOrigin, partner) || string.IsNullOrWhiteSpace(organization) || string.IsNullOrWhiteSpace(room) ||
                string.IsNullOrWhiteSpace(employee) || employee.Length > 100 || name.Length > 150 ||
                expires <= now || expires > now.AddHours(8)) throw new ArgumentException("Invalid meeting handoff.");
            foreach (var old in tickets.Where(x => x.Value.RedeemUntil <= now)) tickets.TryRemove(old.Key, out _);
            if (tickets.Count >= 5000 || (sharedTickets != null && sharedTickets.CountDocuments(
                new BsonDocument("redeemUntil", new BsonDocument("$gt", now.UtcDateTime)), new CountOptions { Limit = 5000 }) >= 5000)) throw new InvalidOperationException("Meeting handoffs are busy. Try again.");
            var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            SaveTicket(ticket, new Ticket(organization, room, ParticipantId(organization, employee), name, expires, now.AddSeconds(60), parentOrigin));
            return ticket;
        }
        public (string Token, string Subject, string Name, DateTimeOffset Expires, string ParentOrigin) Redeem(string ticket, string room, DateTimeOffset now)
        {
            if (!Ready || ticket.Length != 64 || !TakeTicket(ticket, room, out var value) || value == null || value.Room != room ||
                value.RedeemUntil <= now || value.ValidUntil <= now) throw new SecurityTokenValidationException("Meeting handoff expired or invalid.");
            var jwt = new JwtSecurityToken(Issuer, Audience, new[] {
                new Claim("sub", value.Subject), new Claim("name", value.Name),
                new Claim(RoomClaim, value.Room), new Claim("hrm_meeting_org", value.Organization),
                new Claim("jti", Guid.NewGuid().ToString("N"))
            }, now.UtcDateTime, value.ValidUntil.UtcDateTime,
                new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SessionSecret)), SecurityAlgorithms.HmacSha256));
            return (new JwtSecurityTokenHandler().WriteToken(jwt), value.Subject, value.Name, value.ValidUntil, value.ParentOrigin);
        }
        public static TokenValidationParameters Validation(string? secret) => new() {
            ValidIssuer = Issuer, ValidAudience = Audience,
            IssuerSigningKey = new SymmetricSecurityKey(string.IsNullOrEmpty(secret) || secret.Length < 48
                ? RandomNumberGenerator.GetBytes(64) : Encoding.UTF8.GetBytes(secret)),
            ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
            RequireSignedTokens = true, RequireExpirationTime = true, ClockSkew = TimeSpan.Zero,
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 }
        };
    }
}
