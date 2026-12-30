using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Gateways;

namespace Strive.Infrastructure.Data.Repos
{
    public class RecordingRepo : MongoRepo<ConferenceRecording>, IMongoIndexBuilder, IRecordingRepo
    {
        private static readonly RecordingStatus[] ActiveStatuses =
        {
            RecordingStatus.Starting, RecordingStatus.Recording, RecordingStatus.Finalizing,
        };

        static RecordingRepo()
        {
            BsonClassMap.RegisterClassMap<ConferenceRecording>(config =>
            {
                config.AutoMap();
                config.MapIdMember(x => x.RecordingId);
                config.MapMember(x => x.IsActive);
                config.MapMember(x => x.Status).SetSerializer(new EnumSerializer<RecordingStatus>(BsonType.String));
                config.MapMember(x => x.Kind).SetSerializer(new EnumSerializer<RecordingKind>(BsonType.String));
                config.MapMember(x => x.Visibility)
                    .SetSerializer(new EnumSerializer<RecordingVisibility>(BsonType.String));
                // stored as real dates (the default is a tick and offset document) so that they can be queried
                config.MapMember(x => x.StartedAt).SetSerializer(new DateTimeOffsetSerializer(BsonType.DateTime));
                config.MapMember(x => x.EndedAt).SetSerializer(
                    new NullableSerializer<DateTimeOffset>(new DateTimeOffsetSerializer(BsonType.DateTime)));
                config.MapMember(x => x.ExpiresAt).SetSerializer(new DateTimeOffsetSerializer(BsonType.DateTime));
                // never written as null: a request is added to the list in place, which needs a list or nothing there
                config.MapMember(x => x.AccessRequests).SetIgnoreIfNull(true);
                config.SetIgnoreExtraElements(true);
            });
        }

        public RecordingRepo(IOptions<MongoDbOptions> options) : base(options)
        {
        }

        public async Task CreateIndexes()
        {
            // there is at most one unfinished recording per conference
            await Collection.Indexes.CreateOneAsync(new CreateIndexModel<ConferenceRecording>(
                Builders<ConferenceRecording>.IndexKeys.Ascending(x => x.ConferenceId), new CreateIndexOptions<ConferenceRecording>
                {
                    Unique = true,
                    Name = "one_active_recording_per_conference",
                    // only equality is supported by every MongoDB version in partial indexes
                    PartialFilterExpression = new BsonDocument("IsActive", true),
                }));

            await Collection.Indexes.CreateOneAsync(new CreateIndexModel<ConferenceRecording>(
                Builders<ConferenceRecording>.IndexKeys.Ascending(x => x.ShareToken),
                new CreateIndexOptions {Unique = true}));
            await Collection.Indexes.CreateOneAsync(new CreateIndexModel<ConferenceRecording>(
                Builders<ConferenceRecording>.IndexKeys.Ascending(x => x.ExpiresAt)));
            await Collection.Indexes.CreateOneAsync(new CreateIndexModel<ConferenceRecording>(
                Builders<ConferenceRecording>.IndexKeys.Ascending(x => x.HrmOwner),
                new CreateIndexOptions {Sparse = true}));
        }

        public async Task<bool> TryCreate(ConferenceRecording recording)
        {
            try
            {
                await Collection.InsertOneAsync(recording);
                return true;
            }
            catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                return false;
            }
        }

        public Task<ConferenceRecording?> FindById(string recordingId)
        {
            return Collection.Find(x => x.RecordingId == recordingId).FirstOrDefaultAsync()!;
        }

        public Task<ConferenceRecording?> FindByShareToken(string shareToken)
        {
            return Collection.Find(x => x.ShareToken == shareToken).FirstOrDefaultAsync()!;
        }

        public Task<ConferenceRecording?> FindActiveOfConference(string conferenceId)
        {
            return Collection.Find(Builders<ConferenceRecording>.Filter.And(
                    Builders<ConferenceRecording>.Filter.Eq(x => x.ConferenceId, conferenceId),
                    Builders<ConferenceRecording>.Filter.Eq(x => x.IsActive, true))).FirstOrDefaultAsync()!;
        }

        public async Task<IReadOnlyList<ConferenceRecording>> FindOfConference(string conferenceId)
        {
            return await Collection.Find(x => x.ConferenceId == conferenceId)
                .SortByDescending(x => x.StartedAt).ToListAsync();
        }

        public async Task<IReadOnlyList<ConferenceRecording>> FindStartedBy(string participantId, int limit)
        {
            return await Collection.Find(x => x.StartedBy == participantId)
                .SortByDescending(x => x.StartedAt).Limit(limit).ToListAsync();
        }

        public async Task<IReadOnlyList<ConferenceRecording>> FindOfHrmOwner(string owner, int limit)
        {
            return await Collection.Find(x => x.HrmOwner == owner)
                .SortByDescending(x => x.StartedAt).Limit(limit).ToListAsync();
        }

        public async Task<long> SumSizeOfHrmOwner(string owner)
        {
            var sizes = await Collection.Find(x => x.HrmOwner == owner)
                .Project(x => new {x.SizeBytes, x.TracksSizeBytes}).ToListAsync();
            long total = 0;
            foreach (var size in sizes) total += (size.SizeBytes ?? 0) + (size.TracksSizeBytes ?? 0);
            return total;
        }

        public async Task<IReadOnlyList<ConferenceRecording>> FindExpired(DateTimeOffset now)
        {
            // an unfinished recording is never deleted while its recorder may still upload
            return await Collection.Find(Builders<ConferenceRecording>.Filter.And(
                Builders<ConferenceRecording>.Filter.Lte(x => x.ExpiresAt, now),
                Builders<ConferenceRecording>.Filter.Nin(x => x.Status, ActiveStatuses))).ToListAsync();
        }

        public async Task<IReadOnlyList<ConferenceRecording>> FindUnfinishedStartedBefore(DateTimeOffset date)
        {
            return await Collection.Find(Builders<ConferenceRecording>.Filter.And(
                Builders<ConferenceRecording>.Filter.Lt(x => x.StartedAt, date),
                Builders<ConferenceRecording>.Filter.In(x => x.Status, ActiveStatuses))).ToListAsync();
        }

        public Task Update(ConferenceRecording recording)
        {
            return Collection.ReplaceOneAsync(x => x.RecordingId == recording.RecordingId, recording);
        }

        public Task AddAccessRequest(string recordingId, RecordingAccessRequest request)
        {
            return Collection.UpdateOneAsync(x => x.RecordingId == recordingId,
                Builders<ConferenceRecording>.Update.Push(x => x.AccessRequests, request));
        }

        public async Task<bool> ReplaceAccessRequest(string recordingId, RecordingAccessRequest request,
            string expectedStatus)
        {
            var result = await Collection.UpdateOneAsync(Builders<ConferenceRecording>.Filter.And(
                    Builders<ConferenceRecording>.Filter.Eq(x => x.RecordingId, recordingId),
                    Builders<ConferenceRecording>.Filter.ElemMatch(x => x.AccessRequests,
                        x => x.RequestId == request.RequestId && x.Status == expectedStatus)),
                Builders<ConferenceRecording>.Update.Set("AccessRequests.$", request));
            return result.ModifiedCount == 1;
        }

        public Task Delete(string recordingId)
        {
            return Collection.DeleteOneAsync(x => x.RecordingId == recordingId);
        }
    }
}
