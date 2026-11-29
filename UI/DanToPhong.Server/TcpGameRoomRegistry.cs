using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Channels;
using DanToPhong.Protocol;

namespace DanToPhong.Server
{
    internal static class TcpGameRoomRegistry
    {
        private const int DefaultMaxPlayers = 4;
        private const double TickSeconds = 0.05;
        private const double InputTimeoutSeconds = 0.5;
        private const double DisconnectGraceSeconds = 120;
        private const long RaceStartDelayMilliseconds = 3000;
        private const long FinishProtectionMilliseconds = 1500;
        private const float VehicleCollisionRadius = 0.65f;
        internal const int WinnerRewardCoins = 50;
        private static readonly object Gate = new();
        private static readonly Dictionary<string, GameRoom> Rooms = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, string> Membership = new();
        private static readonly Dictionary<int, HashSet<Channel<ResponsePacket>>> RoomStateSubscribers = new();
        private static readonly char[] RoomAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();

        public static ResponsePacket Create(int userId, string username, RequestPacket request, string? avatarPath = null)
        {
            lock (Gate)
            {
                if (request.MaxPlayers.HasValue && request.MaxPlayers.Value is < 1 or > 4)
                    return Failure("maxPlayers must be between 1 and 4.");
                string mapName = SanitizeMap(request.MapName);
                if (!RaceTrackCatalog.TryGet(mapName, out RaceTrackCatalog.RaceTrack track))
                    return Failure("The selected race track is unavailable.");

                RemoveUserInternal(userId);
                string code;
                do
                {
                    byte[] bytes = RandomNumberGenerator.GetBytes(5);
                    code = new string(bytes.Select(value => RoomAlphabet[value % RoomAlphabet.Length]).ToArray());
                } while (Rooms.ContainsKey(code));

                int maxPlayers = request.MaxPlayers ?? DefaultMaxPlayers;
                var room = new GameRoom(code, userId, username, avatarPath, maxPlayers, track);
                Rooms.Add(code, room);
                Membership[userId] = code;
                GameEventDto roomEvent = RecordEvent(room, "ROOM_CREATED", userId, username, 0);
                PublishRoomEvent(room, roomEvent);
                PublishRoomState(room);
                return ToResponse(room, userId, "Room created.");
            }
        }

        public static ResponsePacket SubmitClientState(
            int userId,
            ushort sequence,
            float x,
            float y,
            float z,
            float yaw,
            float speed,
            bool eliminated)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) || !room.IsRacing ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("You are not in a running game.");
                if (!RaceStartReached(room))
                    return Failure("Race has not reached GO yet.");
                if (room.IsFinished || player.IsEliminated || player.DisconnectedAt.HasValue)
                    return Failure("This player cannot submit state in the current race state.");
                if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z) || !IsFinite(yaw) ||
                    !IsFinite(speed) || Math.Abs(x) > 10000f || Math.Abs(y) > 10000f ||
                    Math.Abs(z) > 10000f || Math.Abs(yaw) > 36000f || Math.Abs(speed) > 40f)
                    return Failure("Invalid game state.");
                if (player.LastStateSequence >= 0 &&
                    !UdpStatePacket.IsSequenceNewer(sequence, (ushort)player.LastStateSequence))
                    return Failure("Stale game state.");

                DateTime now = DateTime.UtcNow;
                bool teleported = false;
                if (player.LastStateSequence >= 0)
                {
                    double elapsed = Math.Clamp((now - player.LastStateAt).TotalSeconds, 0.05, 2.0);
                    float maximumDistance = (float)(35d * elapsed + 2d);
                    float dx = x - player.X;
                    float dy = y - player.Y;
                    float dz = z - player.Z;
                    if (dx * dx + dy * dy + dz * dz > maximumDistance * maximumDistance)
                    {
                        teleported = true;
                        Console.WriteLine($"[GAME] {player.Username} teleport accepted ({Math.Sqrt(dx * dx + dy * dy + dz * dz):F1}m)");
                    }
                }

                float previousX = teleported ? x : player.X;
                float previousY = teleported ? y : player.Y;
                float previousZ = teleported ? z : player.Z;
                player.X = x;
                player.Y = y;
                player.Z = z;
                player.Yaw = NormalizeAngle(yaw);
                player.Speed = speed;
                player.UsesClientState = true;
                player.LastStateSequence = sequence;
                player.LastStateAt = now;
                player.LastInputAt = now;

                if (player.NextCheckpoint < room.Track.Checkpoints.Length &&
                    CrossedGate(previousX, previousY, previousZ, x, y, z,
                        room.Track.Checkpoints[player.NextCheckpoint]))
                {
                    player.NextCheckpoint++;
                 
                    RecordEvent(room, "CHECKPOINT", player.UserId, player.Username, player.NextCheckpoint);
                    Console.WriteLine($"[GAME] {player.Username} CHECKPOINT {player.NextCheckpoint}/{room.Track.Checkpoints.Length}");
                }

                if (player.NextCheckpoint == room.Track.Checkpoints.Length &&
                    CrossedGate(previousX, previousY, previousZ, x, y, z, room.Track.Finish))
                    player.FinishGateCrossed = true;

                if (eliminated)
                {
                    player.IsEliminated = true;
                    RecordEvent(room, "PLAYER_ELIMINATED", userId, player.Username, player.NextCheckpoint);
                    ResolveRaceOutcome(room);
                }
                else if (player.FinishGateCrossed && FinishProtectionElapsed(room))
                    FinalizeRace(room, player, byLastStanding: false);

                Simulate(room, now);
                return ToResponse(room, userId, "Client state accepted.");
            }
        }

        public static ResponsePacket ReportScene(int userId, string? sceneName, bool isReady)
        {
            string scene = (sceneName ?? string.Empty).Trim();
            if (scene.Length is 0 or > 64 || scene.Any(ch => !char.IsLetterOrDigit(ch) && ch != ' ' && ch != '_' && ch != '-'))
                return Failure("Invalid scene name.");

            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Join a room before reporting scene state.");

                bool wasReady = IsReady(player);
                bool isSelectionScene = string.Equals(scene, "SelectScene", StringComparison.OrdinalIgnoreCase);
                bool selectionConfirmed = isSelectionScene ? isReady : player.SelectionConfirmed;
                bool changed = !string.Equals(player.SceneName, scene, StringComparison.OrdinalIgnoreCase) ||
                    player.SelectionConfirmed != selectionConfirmed;
                player.SceneName = scene;
                player.SelectionConfirmed = selectionConfirmed;
                player.LastSceneReportAt = DateTime.UtcNow;
                changed |= wasReady != IsReady(player);
                GameEventDto? resetEvent = TryResetRoomForLobby(room);
                if (resetEvent != null)
                {
                    PublishRoomEvent(room, resetEvent);
                    PublishRoomState(room);
                }
                else if (changed)
                    PublishRoomState(room);
                return ToResponse(room, userId, "Scene state updated.");
            }
        }

        public static bool CanInvite(int inviterUserId, int targetUserId, string roomCode)
        {
            lock (Gate)
            {
                return TryGetMemberRoom(inviterUserId, out GameRoom? room) &&
                    string.Equals(room.Code, NormalizeCode(roomCode), StringComparison.OrdinalIgnoreCase) &&
                    !room.IsRacing &&
                    !room.IsLoading &&
                    room.Players.Count < room.MaxPlayers &&
                    !room.Players.ContainsKey(targetUserId);
            }
        }

        public static bool AreRoommates(int firstUserId, int secondUserId)
        {
            lock (Gate)
            {
                return TryGetMemberRoom(firstUserId, out GameRoom? firstRoom) &&
                    TryGetMemberRoom(secondUserId, out GameRoom? secondRoom) &&
                    ReferenceEquals(firstRoom, secondRoom);
            }
        }

        public static List<RoomDto> ListRooms()
        {
            lock (Gate)
            {
                return Rooms.Values
                    .OrderBy(room => room.IsRacing)
                    .ThenBy(room => room.Code, StringComparer.OrdinalIgnoreCase)
                    .Select(room => new RoomDto
                    {
                        Code = room.Code,
                        HostName = room.Players.TryGetValue(room.HostUserId, out GamePlayer? host)
                            ? host.Username
                            : "Unknown",
                        CurrentPlayers = room.Players.Count,
                        MaxPlayers = room.MaxPlayers,
                        IsRacing = room.IsRacing,
                        MapName = room.Track.Name
                    })
                    .ToList();
            }
        }

        public static ResponsePacket Join(int userId, string username, string roomCode, string? avatarPath = null)
        {
            lock (Gate)
            {
                if (!Rooms.TryGetValue(NormalizeCode(roomCode), out GameRoom? room))
                    return Failure("Room not found");
                if (room.Players.ContainsKey(userId))
                    return ToResponse(room, userId, "Already in room.");
                if (room.IsRacing)
                    return Failure("Race already started");
                if (room.Players.Count >= room.MaxPlayers)
                    return Failure("Room is full");

                RemoveUserInternal(userId);
                int spawnIndex = Enumerable.Range(0, 4)
                    .First(index => room.Players.Values.All(player => player.SpawnIndex != index));
                var joinedPlayer = new GamePlayer(userId, username, avatarPath, spawnIndex, room.NextJoinOrder++);
                room.Players.Add(userId, joinedPlayer);
                Membership[userId] = room.Code;
                if (room.IsLoading)
                    InitializePlayerForRace(room, joinedPlayer);
                GameEventDto roomEvent = RecordEvent(room, "PLAYER_JOINED", userId, username, 0);
                PublishRoomEvent(room, roomEvent);
                PublishRoomState(room);
                if (room.IsLoading)
                    PublishLoadScene(room, userId);
                return ToResponse(room, userId, "Joined room.");
            }
        }

        public static ResponsePacket SetMap(int userId, string? mapName)
        {
            string requestedMap = (mapName ?? string.Empty).Trim();
            if (!MapNames.IsAllowed(requestedMap))
                return Failure("Invalid map.");

            string normalizedMap = MapNames.Normalize(requestedMap);
            if (!RaceTrackCatalog.TryGet(normalizedMap, out RaceTrackCatalog.RaceTrack track))
                return Failure("Invalid map.");

            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return Failure("Join a room first.");
                if (room.HostUserId != userId)
                    return Failure("Only the room host can change the map.");
                if (room.IsLoading)
                    return Failure("Race is loading.");
                if (room.IsRacing)
                    return Failure("Race already started");

                if (!string.Equals(room.Track.Name, track.Name, StringComparison.OrdinalIgnoreCase))
                {
                    room.Track = track;
                    PublishRoomState(room);
                }
                return ToResponse(room, userId, "Room map updated.");
            }
        }

        public static ResponsePacket SetCar(int userId, int vehicleIndex, bool ownsVehicle)
        {
            if (vehicleIndex is < 0 or > 24)
                return Failure("Invalid vehicle index.");

            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Join a room first.");
                if (room.IsLoading)
                    return Failure("Race is loading.");
                if (room.IsRacing)
                    return Failure("Race already started");
                if (!ownsVehicle)
                    return Failure("You do not own this vehicle.");

                if (player.VehicleIndex != vehicleIndex)
                {
                    player.VehicleIndex = vehicleIndex;
                    PublishRoomState(room);
                }
                return ToResponse(room, userId, "Room vehicle updated.");
            }
        }

        public static ResponsePacket Leave(int userId)
        {
            lock (Gate)
            {
                RemoveUserInternal(userId);
                return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "Left room." };
            }
        }

        public static ResponsePacket ReturnToLobby(int userId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Join a room before returning to the lobby.");

                if (!room.IsRacing)
                    return ToResponse(room, userId, "Already in the room lobby.");
                if (!RaceStartReached(room))
                    return Failure("Race has not reached GO yet.");

                if (player.ReturnedToLobby)
                    return ToResponse(room, userId, "Waiting for all room players to return to the lobby.");

                player.ReturnedToLobby = true;
                player.Throttle = 0f;
                player.Steer = 0f;
                player.Brake = true;
                GameEventDto returnedEvent = RecordEvent(
                    room, "PLAYER_RETURNED_TO_LOBBY", userId, player.Username, player.NextCheckpoint);
                GameEventDto? resetEvent = TryResetRoomForLobby(room);
                PublishRoomEvent(room, returnedEvent);
                if (resetEvent != null)
                    PublishRoomEvent(room, resetEvent);
                PublishRoomState(room);
                return ToResponse(room, userId, room.IsRacing
                    ? "Waiting for all room players to return to the lobby."
                    : "Room is ready for another match.");
            }
        }

        public static ResponsePacket Start(int userId, RequestPacket request)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return Failure("Join a room first.");
                if (room.HostUserId != userId)
                    return Failure("Only the room host can start the game.");

                if (room.IsLoading)
                    return Failure("Race is loading.");
                if (room.IsRacing)
                    return Failure("Race already started");

                DateTime now = DateTime.UtcNow;
                foreach (GamePlayer player in room.Players.Values)
                    InitializePlayerForRace(room, player, now);
                room.IsLoading = true;
                room.StartAtServerMs = 0;
                foreach (GamePlayer player in room.Players.Values)
                    player.RaceReady = false;
                room.LastSimulationAt = now;
                RecordEvent(room, "RACE_LOADING", userId, room.Players[userId].Username, 0);
                PublishRoomState(room);
                PublishLoadScene(room);
                return ToResponse(room, userId, "Race scene loading.");
            }
        }

        public static ResponsePacket SetRaceReady(int userId, bool isReady)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Join a room first.");
                if (!room.IsLoading)
                    return Failure("Race is not loading.");

                player.RaceReady = isReady;
                if (!TryScheduleRaceStart(room))
                    PublishRoomState(room);
                return ToResponse(room, userId, isReady ? "Race readiness updated." : "Race readiness cleared.");
            }
        }

        public static ResponsePacket State(int userId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return Failure("Join a room first.");
                Simulate(room, DateTime.UtcNow);
                return ToResponse(room, userId, "Room state.");
            }
        }

        public static ResponsePacket SubmitInput(int userId, RequestPacket request)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) || !room.IsRacing)
                    return Failure("You are not in a running game.");
                if (!RaceStartReached(room))
                    return Failure("Race has not reached GO yet.");
                if (!room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Player is not in this room.");
                if (room.IsFinished || player.IsEliminated || player.DisconnectedAt.HasValue)
                    return Failure("This player cannot submit input in the current race state.");
                if (!IsFinite(request.Throttle) || !IsFinite(request.Steer) ||
                    !request.ClientTick.HasValue || !request.ClientTimestampMs.HasValue)
                    return Failure("Invalid game input.");
                if (request.ClientTick.Value <= player.LastClientTick)
                    return Failure("Stale game input.");
                if (Math.Abs(request.Throttle!.Value) > 1f || Math.Abs(request.Steer!.Value) > 1f)
                    return Failure("Game input is outside the permitted range.");

                player.Throttle = request.Throttle.Value;
                player.Steer = request.Steer.Value;
                player.Brake = request.Brake == true;
                player.LastInputAt = DateTime.UtcNow;
                player.LastClientTick = request.ClientTick.Value;

                Simulate(room, player.LastInputAt);
                return ToResponse(room, userId, "Snapshot.");
            }
        }

        public static bool SubmitUdpInput(
            int userId,
            uint sequence,
            float throttle,
            float steer,
            bool brake)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) || !room.IsRacing ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player) ||
                    !RaceStartReached(room) ||
                    room.IsFinished || player.IsEliminated || player.DisconnectedAt.HasValue ||
                    sequence <= player.LastClientTick ||
                    !float.IsFinite(throttle) || !float.IsFinite(steer) ||
                    Math.Abs(throttle) > 1f || Math.Abs(steer) > 1f)
                    return false;

                DateTime now = DateTime.UtcNow;
                player.Throttle = throttle;
                player.Steer = steer;
                player.Brake = brake;
                player.LastInputAt = now;
                player.LastClientTick = sequence;
                Simulate(room, now);
                return true;
            }
        }

        public static bool TryGetNextUdpSequence(int userId, out uint nextSequence)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) || !room.IsRacing ||
                    !room.Players.TryGetValue(userId, out GamePlayer? player) ||
                    player.DisconnectedAt.HasValue || player.IsEliminated || room.IsFinished)
                {
                    nextSequence = 0;
                    return false;
                }

                long next = Math.Max(1L, player.LastClientTick + 1);
                if (next > uint.MaxValue)
                {
                    nextSequence = 0;
                    return false;
                }

                nextSequence = (uint)next;
                return true;
            }
        }

        public static ResponsePacket SubmitEvent(int userId, RequestPacket request)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) || !room.IsRacing)
                    return Failure("You are not in a running game.");
                if (!RaceStartReached(room))
                    return Failure("Race has not reached GO yet.");
                if (!room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("Player is not in this room.");
                if (room.IsFinished)
                    return Failure("The race result has already been recorded.");

                string eventType = (request.GameEventType ?? string.Empty).Trim().ToUpperInvariant();
                if (eventType == "ELIMINATE")
                {
                    if (player.IsEliminated)
                        return Failure("Player was already eliminated.");
                    player.IsEliminated = true;
                    player.Throttle = 0f;
                    player.Steer = 0f;
                    player.Brake = true;
                    RecordEvent(room, "PLAYER_ELIMINATED", userId, player.Username, player.NextCheckpoint);
                    ResolveRaceOutcome(room);
                    PublishRoomState(room);
                    return ToResponse(room, userId, "Player eliminated.");
                }

                if (eventType is "CHECKPOINT" or "FINISH")
                    return Failure("Checkpoint and finish events are determined by the server.");
                return Failure("Unsupported game event.");
            }
        }

        public static ResponsePacket Spectate(int userId, string roomCode)
        {
            lock (Gate)
            {
                if (!Rooms.TryGetValue(NormalizeCode(roomCode), out GameRoom? room) || !room.IsRacing)
                    return Failure("A running game with that room code was not found.");
                if (room.Players.ContainsKey(userId))
                    return ToResponse(room, userId, "Player state restored.");

                RemoveUserInternal(userId);
                room.Spectators.Add(userId);
                Membership[userId] = room.Code;
                return ToResponse(room, userId, "Spectating game.");
            }
        }

        public static ResponsePacket Reconnect(int userId, string? roomCode)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room) ||
                    !string.IsNullOrWhiteSpace(roomCode) &&
                    !string.Equals(room.Code, NormalizeCode(roomCode), StringComparison.OrdinalIgnoreCase) ||
                    !room.IsRacing)
                    return Failure("No reconnectable race was found.");

                if (room.Spectators.Contains(userId))
                    return ToResponse(room, userId, "Spectating state restored.");
                if (!room.Players.TryGetValue(userId, out GamePlayer? player))
                    return Failure("No reconnectable race was found.");

                player.DisconnectedAt = null;
                player.Throttle = 0f;
                player.Steer = 0f;
                player.Brake = true;
                player.LastInputAt = DateTime.UtcNow;
                RecordEvent(room, "PLAYER_RECONNECTED", userId, player.Username, player.NextCheckpoint);
                return ToResponse(room, userId, "Race state restored.");
            }
        }

        public static bool TryBeginWinnerReward(int userId, out string roomCode, out Guid matchId, out int winnerUserId)
        {
            lock (Gate)
            {
                GameRoom? room = null;
                if (TryGetMemberRoom(userId, out GameRoom? memberRoom))
                {
                    if (IsWinnerRewardPending(memberRoom))
                        room = memberRoom;
                }
                else
                {
                    room = Rooms.Values.FirstOrDefault(IsWinnerRewardPending);
                }
                if (room?.WinnerUserId is int claimedWinnerId)
                {
                    room.WinnerRewardInProgress = true;
                    roomCode = room.Code;
                    matchId = room.MatchId;
                    winnerUserId = claimedWinnerId;
                    return true;
                }
                roomCode = string.Empty;
                matchId = Guid.Empty;
                winnerUserId = 0;
                return false;
            }
        }

        public static void CompleteWinnerReward(string roomCode, bool succeeded, int coins = 0)
        {
            lock (Gate)
            {
                if (Rooms.TryGetValue(roomCode, out GameRoom? room))
                {
                    room.WinnerRewardInProgress = false;
                    room.WinnerRewarded = succeeded;
                    if (succeeded)
                    {
                        room.WinnerCoins = coins;
                        PublishGameResult(room);
                        if (room.Players.Count == 0 && room.Spectators.Count == 0)
                            Rooms.Remove(roomCode);
                    }
                }
            }
        }

        public static ResponsePacket SendChat(int userId, string? message)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return Failure("Join a room first.");
                string text = (message ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
                if (text.Length is < 1 or > 120 || text.Any(char.IsControl))
                    return Failure("Chat message must contain 1 to 120 printable characters.");

                room.ChatMessages.Add(new RoomChatMessageDto
                {
                    MessageId = ++room.NextMessageId,
                    Username = room.Players.TryGetValue(userId, out GamePlayer? player) ? player.Username : "Player",
                    Message = text,
                    ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
                if (room.ChatMessages.Count > 100)
                    room.ChatMessages.RemoveRange(0, room.ChatMessages.Count - 100);
                return ChatResponse(room, 0);
            }
        }

        public static ResponsePacket PollChat(int userId, long afterMessageId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return Failure("Join a room first.");
                return ChatResponse(room, Math.Max(0, afterMessageId));
            }
        }

        public static void RemoveUser(int userId)
        {
            lock (Gate)
                RemoveUserInternal(userId);
        }

        public static int? DisconnectUser(int userId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return null;
                if (RaceStartReached(room) && room.Players.TryGetValue(userId, out GamePlayer? player))
                {
                    if (player.DisconnectedAt.HasValue)
                        return room.WinnerUserId;
                    player.DisconnectedAt = DateTime.UtcNow;
                    player.IsEliminated = true;
                    player.Throttle = 0f;
                    player.Steer = 0f;
                    player.Brake = true;
                    player.LeftEventPublished = true;
                    GameEventDto disconnectEvent =
                        RecordEvent(room, "PLAYER_LEFT", userId, player.Username, player.NextCheckpoint);
                    PublishRoomEvent(room, disconnectEvent);
                    if (room.HostUserId == userId)
                        PromoteHost(room);
                    ResolveRaceOutcome(room);
                    PublishRoomState(room);
                    return room.WinnerUserId;
                }
                RemoveUserInternal(userId);
                return null;
            }
        }

        public static List<GameEventDto> ReadEventsAfter(int userId, ref long lastEventId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return new List<GameEventDto>();

                long eventCursor = lastEventId;
                List<GameEventDto> events = room.Events
                    .Where(gameEvent => gameEvent.EventId > eventCursor)
                    .ToList();
                if (events.Count > 0)
                    lastEventId = events[events.Count - 1].EventId;
                else if (room.Events.Count > 0 && lastEventId < room.Events[0].EventId - 1)
                    lastEventId = room.Events[0].EventId - 1;
                return events;
            }
        }

        public static RoomStateSubscription? SubscribeRoomState(int userId)
        {
            lock (Gate)
            {
                if (!TryGetMemberRoom(userId, out GameRoom? room))
                    return null;

                var channel = Channel.CreateUnbounded<ResponsePacket>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false
                });
                if (!RoomStateSubscribers.TryGetValue(userId, out HashSet<Channel<ResponsePacket>>? channels))
                {
                    channels = new HashSet<Channel<ResponsePacket>>();
                    RoomStateSubscribers.Add(userId, channels);
                }
                channels.Add(channel);
                channel.Writer.TryWrite(CreateRoomStatePush(room, userId));
                return new RoomStateSubscription(channel, () => UnsubscribeRoomState(userId, channel));
            }
        }

        public static void CloseRoomStateSubscriptions(int userId)
        {
            lock (Gate)
            {
                if (!RoomStateSubscribers.Remove(userId, out HashSet<Channel<ResponsePacket>>? channels))
                    return;
                foreach (Channel<ResponsePacket> channel in channels)
                    channel.Writer.TryComplete();
            }
        }

        private static void UnsubscribeRoomState(int userId, Channel<ResponsePacket> channel)
        {
            lock (Gate)
            {
                if (RoomStateSubscribers.TryGetValue(userId, out HashSet<Channel<ResponsePacket>>? channels))
                {
                    channels.Remove(channel);
                    if (channels.Count == 0)
                        RoomStateSubscribers.Remove(userId);
                }
                channel.Writer.TryComplete();
            }
        }

        private static void PublishRoomEvent(GameRoom room, GameEventDto roomEvent)
        {
            foreach (int userId in room.Players.Keys.Concat(room.Spectators).Distinct().ToArray())
            {
                if (!RoomStateSubscribers.TryGetValue(userId, out HashSet<Channel<ResponsePacket>>? channels))
                    continue;

                ResponsePacket push = ToResponse(room, userId, "Room event.");
                push.Command = Commands.GameEvent;
                push.Event = roomEvent.Type;
                push.GameEvent = roomEvent;
                foreach (Channel<ResponsePacket> channel in channels)
                    channel.Writer.TryWrite(push);
            }
        }

        private static void PublishRoomState(GameRoom room)
        {
            foreach (GamePlayer player in room.Players.Values)
            {
                if (!RoomStateSubscribers.TryGetValue(player.UserId, out HashSet<Channel<ResponsePacket>>? channels))
                    continue;

                ResponsePacket push = CreateRoomStatePush(room, player.UserId);
                foreach (Channel<ResponsePacket> channel in channels)
                    channel.Writer.TryWrite(push);
            }
        }

        private static ResponsePacket CreateRoomStatePush(GameRoom room, int userId)
        {
            ResponsePacket push = ToResponse(room, userId, "Room state updated.");
            push.Command = Commands.GameRoomState;
            push.Event = Commands.GameRoomState;
            push.GameEvent = null;
            return push;
        }

        private static void PublishLoadScene(GameRoom room)
        {
            foreach (GamePlayer player in room.Players.Values)
                PublishLoadScene(room, player.UserId);
        }

        private static void PublishLoadScene(GameRoom room, int userId)
        {
            if (!RoomStateSubscribers.TryGetValue(userId, out HashSet<Channel<ResponsePacket>>? channels))
                return;

            ResponsePacket push = ToResponse(room, userId, "Load the selected race scene.");
            push.Command = Commands.LoadScene;
            push.Event = Commands.LoadScene;
            push.SceneName = room.Track.Name;
            push.GameEvent = null;
            foreach (Channel<ResponsePacket> channel in channels)
                channel.Writer.TryWrite(push);
        }

        private static void PublishStartRace(GameRoom room)
        {
            foreach (GamePlayer player in room.Players.Values)
            {
                if (!RoomStateSubscribers.TryGetValue(player.UserId, out HashSet<Channel<ResponsePacket>>? channels))
                    continue;

                ResponsePacket push = ToResponse(room, player.UserId, "Race start scheduled.");
                push.Command = Commands.StartRace;
                push.Event = Commands.StartRace;
                push.StartAtServerMs = room.StartAtServerMs;
                push.GameEvent = null;
                foreach (Channel<ResponsePacket> channel in channels)
                    channel.Writer.TryWrite(push);
            }
        }

        private static void PublishRaceCancelled(GameRoom room)
        {
            foreach (GamePlayer player in room.Players.Values)
            {
                if (!RoomStateSubscribers.TryGetValue(player.UserId, out HashSet<Channel<ResponsePacket>>? channels))
                    continue;

                ResponsePacket push = ToResponse(room, player.UserId, "Race loading was cancelled.");
                push.Command = Commands.RaceCancelled;
                push.Event = Commands.RaceCancelled;
                push.GameEvent = null;
                foreach (Channel<ResponsePacket> channel in channels)
                    channel.Writer.TryWrite(push);
            }
        }

        private static void InitializePlayerForRace(GameRoom room, GamePlayer player, DateTime? currentTime = null)
        {
            DateTime now = currentTime ?? DateTime.UtcNow;
            RaceTrackCatalog.RaceSpawn spawn = room.Track.Spawns[player.SpawnIndex % room.Track.Spawns.Length];
            player.X = spawn.X;
            player.Y = spawn.Y;
            player.Z = spawn.Z;
            player.Yaw = NormalizeAngle(spawn.Yaw);
            player.Speed = 0f;
            player.Throttle = 0f;
            player.Steer = 0f;
            player.Brake = false;
            player.Initialized = true;
            player.LastInputAt = now;
            player.LastClientTick = -1;
            player.LastStateSequence = -1;
            player.UsesClientState = false;
            player.NextCheckpoint = 0;
            player.IsEliminated = false;
            player.IsFinished = false;
            player.FinishGateCrossed = false;
            player.DisconnectedAt = null;
            player.LeftEventPublished = false;
        }

        private static bool TryScheduleRaceStart(GameRoom room)
        {
            if (!room.IsLoading || room.Players.Count == 0 ||
                room.Players.Values.Any(player => !player.RaceReady))
                return false;

            room.IsLoading = false;
            room.IsRacing = true;
            room.StartAtServerMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + RaceStartDelayMilliseconds;
            room.LastSimulationAt = DateTime.UtcNow;
            RecordEvent(room, "RACE_STARTED", room.HostUserId, room.Players[room.HostUserId].Username, 0);
            PublishRoomState(room);
            PublishStartRace(room);
            return true;
        }

        private static void CancelRaceLoading(GameRoom room)
        {
            room.IsLoading = false;
            room.IsRacing = false;
            room.StartAtServerMs = 0;
            foreach (GamePlayer player in room.Players.Values)
                player.RaceReady = false;
            PublishRaceCancelled(room);
            PublishRoomState(room);
        }

        private static bool RaceStartReached(GameRoom room) =>
            room.IsRacing && room.StartAtServerMs > 0 &&
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= room.StartAtServerMs;

        private static GameEventDto RecordEvent(GameRoom room, string type, int userId, string username, int checkpointIndex)
        {
            var gameEvent = new GameEventDto
            {
                EventId = ++room.NextEventId,
                Type = type,
                UserId = userId,
                Username = username,
                CheckpointIndex = checkpointIndex,
                ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            room.Events.Add(gameEvent);
            if (room.Events.Count > 128)
                room.Events.RemoveRange(0, room.Events.Count - 128);
            return gameEvent;
        }

        private static void ResolveRaceOutcome(GameRoom room)
        {
            if (!RaceStartReached(room) || room.IsFinished)
                return;

            GamePlayer[] activePlayers = room.Players.Values
                .Where(player => !player.IsEliminated &&
                    !player.DisconnectedAt.HasValue &&
                    !player.IsFinished)
                .ToArray();
            if (activePlayers.Length == 1)
                FinalizeRace(room, activePlayers[0], byLastStanding: true);
            else if (activePlayers.Length == 0)
                FinalizeRace(room, null, byLastStanding: false);
        }

        private static bool IsWinnerRewardPending(GameRoom room) =>
            room.IsFinished && room.WinnerUserId.HasValue &&
            !room.WinnerRewardInProgress && !room.WinnerRewarded;

        private static void FinalizeRace(GameRoom room, GamePlayer? winner, bool byLastStanding)
        {
            if (room.IsFinished)
                return;

            room.IsFinished = true;
            room.ByLastStanding = winner != null && byLastStanding;
            room.WinnerUserId = winner?.UserId;
            room.WinnerUsername = winner?.Username;
            room.WinnerSlot = winner?.SpawnIndex ?? -1;
            room.WinnerRewards = winner == null ? 0 : WinnerRewardCoins;
            room.WinnerCoins = 0;
            room.GameResultEvent = null;
            if (winner != null)
            {
                winner.IsFinished = true;
                if (!byLastStanding)
                    RecordEvent(room, "FINISH", winner.UserId, winner.Username, winner.NextCheckpoint);
            }
            else
            {
                PublishGameResult(room);
            }
            PublishRoomState(room);
        }

        private static void PublishGameResult(GameRoom room)
        {
            if (!room.IsFinished || room.GameResultEvent != null)
                return;

            GameEventDto result = RecordEvent(
                room,
                Commands.GameResult,
                room.WinnerUserId ?? 0,
                room.WinnerUsername ?? "SYSTEM",
                0);
            result.WinnerSlot = room.WinnerSlot;
            result.ByLastStanding = room.ByLastStanding;
            result.Rewards = room.WinnerRewards;
            result.Coins = room.WinnerCoins;
            result.ResultMessage = !room.WinnerUserId.HasValue
                ? "NOBODY FINISHED IN TIME!"
                : room.ByLastStanding
                    ? room.WinnerUsername + " wins by last standing."
                    : room.WinnerUsername + " won the race!";
            room.GameResultEvent = result;
            room.WinnerRewarded = true;
            PublishRoomEvent(room, result);
            PublishRoomState(room);
        }

        private static void PromoteHost(GameRoom room)
        {
            GamePlayer? nextHost = room.Players.Values
                .Where(player => !player.DisconnectedAt.HasValue)
                .OrderBy(player => player.JoinOrder)
                .FirstOrDefault();
            if (nextHost != null)
                room.HostUserId = nextHost.UserId;
        }

        private static ResponsePacket ChatResponse(GameRoom room, long afterMessageId)
        {
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Command = Commands.ChatPoll,
                ChatMessages = room.ChatMessages
                    .Where(message => message.MessageId > afterMessageId)
                    .Take(50)
                    .ToList()
            };
        }

        private static bool IsReady(GamePlayer player) =>
            player.SelectionConfirmed &&
            DateTime.UtcNow - player.LastSceneReportAt <= TimeSpan.FromSeconds(8);

        private static GameEventDto? TryResetRoomForLobby(GameRoom room)
        {
            DateTime now = DateTime.UtcNow;
            GamePlayer[] connectedPlayers = room.Players.Values
                .Where(player => !player.DisconnectedAt.HasValue)
                .ToArray();
            if (!room.IsRacing ||
                room.IsFinished && room.WinnerUserId.HasValue && room.GameResultEvent == null ||
                connectedPlayers.Length == 0 ||
                !RaceStartReached(room) ||
                connectedPlayers.Any(player =>
                    !player.ReturnedToLobby ||
                    !string.Equals(player.SceneName, "LobbyScene", StringComparison.OrdinalIgnoreCase) ||
                    now - player.LastSceneReportAt > TimeSpan.FromSeconds(8)))
                return null;

            foreach (GamePlayer disconnected in room.Players.Values
                         .Where(player => player.DisconnectedAt.HasValue)
                         .ToArray())
            {
                Membership.Remove(disconnected.UserId);
                room.Players.Remove(disconnected.UserId);
                CloseRoomStateSubscriptions(disconnected.UserId);
            }

            room.IsRacing = false;
            room.IsLoading = false;
            room.StartAtServerMs = 0;
            room.MatchId = Guid.NewGuid();
            room.IsFinished = false;
            room.WinnerUserId = null;
            room.WinnerUsername = null;
            room.WinnerSlot = -1;
            room.ByLastStanding = false;
            room.WinnerRewards = 0;
            room.WinnerCoins = 0;
            room.GameResultEvent = null;
            room.WinnerRewardInProgress = false;
            room.WinnerRewarded = false;
            room.LastSimulationAt = now;
            room.Events.Clear();
            PromoteHost(room);
            foreach (GamePlayer player in room.Players.Values)
            {
                player.ReturnedToLobby = false;
                player.SelectionConfirmed = false;
                player.RaceReady = false;
                player.Initialized = false;
                player.Speed = 0f;
                player.Throttle = 0f;
                player.Steer = 0f;
                player.Brake = false;
                player.LastClientTick = -1;
                player.LastStateSequence = -1;
                player.UsesClientState = false;
                player.NextCheckpoint = 0;
                player.IsEliminated = false;
                player.IsFinished = false;
                player.FinishGateCrossed = false;
                player.DisconnectedAt = null;
                player.LeftEventPublished = false;
            }
            return RecordEvent(room, "ROOM_RESET", 0, "SYSTEM", 0);
        }

        private static void Simulate(GameRoom room, DateTime now)
        {
            if (!RaceStartReached(room) || room.IsFinished)
                return;

            int[] expiredPlayers = room.Players.Values
                .Where(player => player.DisconnectedAt.HasValue &&
                    (now - player.DisconnectedAt.Value).TotalSeconds > DisconnectGraceSeconds)
                .Select(player => player.UserId)
                .ToArray();
            foreach (int expiredUserId in expiredPlayers)
                RemoveUserInternal(expiredUserId, resolveOutcome: false);
            if (expiredPlayers.Length > 0)
                ResolveRaceOutcome(room);
            if (!Rooms.ContainsKey(room.Code))
                return;
            if (room.IsFinished)
                return;

            double elapsed = (now - room.LastSimulationAt).TotalSeconds;
            if (elapsed < TickSeconds)
                return;

            int steps = Math.Clamp((int)(elapsed / TickSeconds), 1, 4);
            room.LastSimulationAt = now;
            float dt = (float)TickSeconds;

            foreach (GamePlayer player in room.Players.Values)
            {
                if (!player.Initialized || player.IsEliminated || player.DisconnectedAt.HasValue)
                    continue;
                if (player.UsesClientState)
                    continue;

                if ((now - player.LastInputAt).TotalSeconds > InputTimeoutSeconds)
                {
                    player.Throttle = 0f;
                    player.Steer = 0f;
                    player.Brake = true;
                }

                for (int i = 0; i < steps; i++)
                {
                    float previousX = player.X;
                    float previousY = player.Y;
                    float previousZ = player.Z;
                    float acceleration = player.Brake ? 18f : player.Throttle >= 0f ? 12f : 8f;
                    player.Speed += player.Throttle * acceleration * dt;
                    if (player.Brake || Math.Abs(player.Throttle) < 0.01f)
                        player.Speed = MoveTowards(player.Speed, 0f, (player.Brake ? 18f : 2f) * dt);
                    player.Speed = Math.Clamp(player.Speed, -5f, 25f);

                    float turnRate = 65f * Math.Min(Math.Abs(player.Speed) / 8f, 1f);
                    player.Yaw = NormalizeAngle(player.Yaw + player.Steer * turnRate * dt);
                    double radians = player.Yaw * Math.PI / 180d;
                    player.X += (float)Math.Cos(radians) * player.Speed * dt;
                    player.Z -= (float)Math.Sin(radians) * player.Speed * dt;

                    if (player.NextCheckpoint < room.Track.Checkpoints.Length &&
                        CrossedGate(previousX, previousY, previousZ, player.X, player.Y, player.Z,
                            room.Track.Checkpoints[player.NextCheckpoint]))
                    {
                        player.NextCheckpoint++;
                        RecordEvent(room, "CHECKPOINT", player.UserId, player.Username, player.NextCheckpoint);
                    }

                    if (player.NextCheckpoint == room.Track.Checkpoints.Length &&
                        CrossedGate(previousX, previousY, previousZ, player.X, player.Y, player.Z, room.Track.Finish))
                        player.FinishGateCrossed = true;

                    if (player.FinishGateCrossed && FinishProtectionElapsed(room))
                    {
                        FinalizeRace(room, player, byLastStanding: false);
                        return;
                    }
                }
            }
        }

        private static bool FinishProtectionElapsed(GameRoom room) =>
            HasFinishProtectionElapsed(room.StartAtServerMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        internal static bool HasFinishProtectionElapsed(long startAtServerMs, long serverNowMs) =>
            serverNowMs >= startAtServerMs + FinishProtectionMilliseconds;

        private static bool CrossedGate(
            float startX, float startY, float startZ,
            float endX, float endY, float endZ,
            RaceTrackCatalog.RaceGate gate)
        {
            float radius = VehicleCollisionRadius;
            float minX = gate.X - gate.ExtentX - radius;
            float maxX = gate.X + gate.ExtentX + radius;
            float minY = gate.Y - gate.ExtentY - 1f;
            float maxY = gate.Y + gate.ExtentY + 1f;
            float minZ = gate.Z - gate.ExtentZ - radius;
            float maxZ = gate.Z + gate.ExtentZ + radius;
            float near = 0f;
            float far = 1f;

            return ClipAxis(startX, endX - startX, minX, maxX, ref near, ref far) &&
                   ClipAxis(startY, endY - startY, minY, maxY, ref near, ref far) &&
                   ClipAxis(startZ, endZ - startZ, minZ, maxZ, ref near, ref far);
        }

        private static bool ClipAxis(float start, float delta, float min, float max, ref float near, ref float far)
        {
            if (Math.Abs(delta) < 0.0001f)
                return start >= min && start <= max;

            float first = (min - start) / delta;
            float second = (max - start) / delta;
            if (first > second)
                (first, second) = (second, first);
            near = Math.Max(near, first);
            far = Math.Min(far, second);
            return near <= far;
        }

        private static ResponsePacket ToResponse(GameRoom room, int userId, string message)
        {
            long serverTick = ++room.ServerTick;
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            room.Players.TryGetValue(userId, out GamePlayer? currentPlayer);
            int slot = currentPlayer?.SpawnIndex ?? 0;
            List<RoomPlayerDto> roomPlayers = room.Players.Values
                .OrderBy(player => player.SpawnIndex)
                .Select(player => new RoomPlayerDto
                {
                    UserId = player.UserId,
                    Username = player.Username,
                    AvatarPath = player.AvatarPath,
                    SceneName = player.SceneName ?? string.Empty,
                    VehicleIndex = player.VehicleIndex,
                    SpawnIndex = player.SpawnIndex,
                    IsHost = room.HostUserId == player.UserId,
                    IsReady = IsReady(player),
                    IsRaceReady = player.RaceReady,
                    IsReturnedToLobby = player.ReturnedToLobby
                })
                .ToList();
            int readyPlayerCount = roomPlayers.Count(player => player.IsReady);
            int raceReadyPlayerCount = roomPlayers.Count(player => player.IsRaceReady);
            GameEventDto? resultEvent = room.GameResultEvent;
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Command = room.IsRacing ? Commands.GameSnapshot : Commands.GameRoomState,
                Message = message,
                RoomId = room.Code,
                PlayerCount = room.Players.Count,
                MaxPlayers = room.MaxPlayers,
                SpawnIndex = slot,
                Slot = slot,
                IsHost = room.HostUserId == userId,
                IsSpectator = room.Spectators.Contains(userId),
                IsReturnedToLobby = room.Players.TryGetValue(userId, out GamePlayer? roomPlayer) &&
                    roomPlayer.ReturnedToLobby,
                IsRacing = room.IsRacing,
                IsLoading = room.IsLoading,
                CanStart = room.HostUserId == userId &&
                    room.Players.Count >= 1 &&
                    !room.IsLoading &&
                    !room.IsRacing,
                ReadyPlayerCount = readyPlayerCount,
                UnreadyPlayerCount = room.Players.Count - readyPlayerCount,
                RaceReadyPlayerCount = raceReadyPlayerCount,
                StartAtServerMs = room.StartAtServerMs,
                RoomPlayers = roomPlayers,
                GameFinished = room.IsFinished,
                WinnerUserId = room.WinnerUserId,
                WinnerUsername = room.WinnerUsername,
                WinnerSlot = room.WinnerSlot,
                ByLastStanding = room.ByLastStanding,
                Rewards = room.WinnerRewards,
                Coins = room.WinnerCoins,
                ResultMessage = resultEvent?.ResultMessage,
                MapName = room.Track.Name,
                ServerTick = serverTick,
                ServerTimestampMs = timestamp,
                GamePlayers = room.Players.Values
                    .Where(player => player.Initialized)
                    .Select(player => new GamePlayerSnapshotDto
                    {
                        UserId = player.UserId,
                        Username = player.Username,
                        SpawnIndex = player.SpawnIndex,
                        VehicleIndex = player.VehicleIndex,
                        Sequence = player.LastStateSequence >= 0 ? player.LastStateSequence : 0,
                        PositionX = player.X,
                        PositionY = player.Y,
                        PositionZ = player.Z,
                        RotationX = 0f,
                        RotationY = player.Yaw,
                        RotationZ = 0f,
                        RotationW = 1f,
                        VelocityX = (float)Math.Cos(player.Yaw * Math.PI / 180d) * player.Speed,
                        VelocityY = 0f,
                        VelocityZ = -(float)Math.Sin(player.Yaw * Math.PI / 180d) * player.Speed,
                        CheckpointsCompleted = player.NextCheckpoint,
                        IsEliminated = player.IsEliminated,
                        IsFinished = player.IsFinished,
                        IsDisconnected = player.DisconnectedAt.HasValue,
                        ServerTimestampMs = timestamp
                    })
                    .ToList(),
                GameEvent = room.Events.Count > 0 ? room.Events[room.Events.Count - 1] : null
            };
        }

        private static void RemoveUserInternal(int userId)
        {
            RemoveUserInternal(userId, resolveOutcome: true);
        }

        private static void RemoveUserInternal(int userId, bool resolveOutcome)
        {
            if (!Membership.TryGetValue(userId, out string? roomCode))
                return;

            Membership.Remove(userId);
            if (!Rooms.TryGetValue(roomCode, out GameRoom? room))
            {
                CloseRoomStateSubscriptions(userId);
                return;
            }

            bool wasRacing = room.IsRacing && RaceStartReached(room) && !room.IsFinished;
            bool wasScheduled = room.IsRacing && !RaceStartReached(room) && !room.IsFinished;
            GameEventDto? leaveEvent = null;
            if (room.Players.TryGetValue(userId, out GamePlayer? leavingPlayer))
            {
                if (wasRacing)
                    leavingPlayer.IsEliminated = true;
                if (!leavingPlayer.LeftEventPublished)
                {
                    leaveEvent = RecordEvent(room, "PLAYER_LEFT", userId,
                        leavingPlayer.Username, leavingPlayer.NextCheckpoint);
                    leavingPlayer.LeftEventPublished = true;
                }
            }
            room.Players.Remove(userId);
            room.Spectators.Remove(userId);
            CloseRoomStateSubscriptions(userId);
            if (room.Players.Count == 0)
            {
                if (resolveOutcome && wasRacing)
                    ResolveRaceOutcome(room);
                if (room.Spectators.Count == 0 &&
                    (!room.IsFinished || !room.WinnerUserId.HasValue || room.WinnerRewarded))
                    Rooms.Remove(roomCode);
                return;
            }
            if (room.HostUserId == userId && room.Players.Count > 0)
                PromoteHost(room);
            if (leaveEvent != null)
                PublishRoomEvent(room, leaveEvent);
            if (resolveOutcome && wasRacing)
                ResolveRaceOutcome(room);
            if (wasScheduled)
                CancelRaceLoading(room);
            else if (!room.IsLoading || !TryScheduleRaceStart(room))
                PublishRoomState(room);
        }

        private static bool TryGetMemberRoom(int userId, out GameRoom room)
        {
            if (Membership.TryGetValue(userId, out string? code) && Rooms.TryGetValue(code, out GameRoom? found))
            {
                room = found;
                return true;
            }
            room = null!;
            return false;
        }

        private static string NormalizeCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

        private static string SanitizeMap(string? mapName)
        {
            return MapNames.Normalize(mapName?.Trim());
        }

        private static bool IsFinite(float? value) => value.HasValue && !float.IsNaN(value.Value) && !float.IsInfinity(value.Value);

        private static float NormalizeAngle(float value)
        {
            value %= 360f;
            return value < 0f ? value + 360f : value;
        }

        private static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Math.Abs(target - current) <= maxDelta)
                return target;
            return current + Math.Sign(target - current) * maxDelta;
        }

        private static ResponsePacket Failure(string message) => new()
        {
            Success = false,
            Code = ErrorCodes.InvalidInput,
            Message = message
        };

        private sealed class GameRoom
        {
            public GameRoom(
                string code,
                int hostUserId,
                string hostUsername,
                string? hostAvatarPath,
                int maxPlayers,
                RaceTrackCatalog.RaceTrack track)
            {
                Code = code;
                HostUserId = hostUserId;
                MaxPlayers = maxPlayers;
                Track = track;
                Players.Add(hostUserId, new GamePlayer(hostUserId, hostUsername, hostAvatarPath, 0, 0));
                NextJoinOrder = 1;
            }

            public string Code { get; }
            public int HostUserId { get; set; }
            public int MaxPlayers { get; }
            public RaceTrackCatalog.RaceTrack Track { get; set; }
            public Guid MatchId { get; set; } = Guid.NewGuid();
            public Dictionary<int, GamePlayer> Players { get; } = new();
            public HashSet<int> Spectators { get; } = new();
            public List<RoomChatMessageDto> ChatMessages { get; } = new();
            public long NextJoinOrder { get; set; }
            public long NextMessageId { get; set; }
            public int? WinnerUserId { get; set; }
            public string? WinnerUsername { get; set; }
            public int WinnerSlot { get; set; } = -1;
            public bool IsFinished { get; set; }
            public bool ByLastStanding { get; set; }
            public int WinnerRewards { get; set; }
            public int WinnerCoins { get; set; }
            public GameEventDto? GameResultEvent { get; set; }
            public bool WinnerRewardInProgress { get; set; }
            public bool WinnerRewarded { get; set; }
            public bool IsLoading { get; set; }
            public bool IsRacing { get; set; }
            public long StartAtServerMs { get; set; }
            public long ServerTick { get; set; }
            public DateTime LastSimulationAt { get; set; } = DateTime.UtcNow;
            public long NextEventId { get; set; }
            public List<GameEventDto> Events { get; } = new();
        }

        private sealed class GamePlayer
        {
            public GamePlayer(int userId, string username, string? avatarPath, int spawnIndex, long joinOrder)
            {
                UserId = userId;
                Username = username;
                AvatarPath = avatarPath;
                SpawnIndex = spawnIndex;
                JoinOrder = joinOrder;
                LastInputAt = DateTime.UtcNow;
            }

            public int UserId { get; }
            public string Username { get; }
            public string? AvatarPath { get; }
            public int SpawnIndex { get; }
            public long JoinOrder { get; }
            public int VehicleIndex { get; set; }
            public bool Initialized { get; set; }
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }
            public float Yaw { get; set; }
            public float Speed { get; set; }
            public float Throttle { get; set; }
            public float Steer { get; set; }
            public bool Brake { get; set; }
            public DateTime LastInputAt { get; set; }
            public string? SceneName { get; set; }
            public DateTime LastSceneReportAt { get; set; } = DateTime.MinValue;
            public bool SelectionConfirmed { get; set; }
            public bool RaceReady { get; set; }
            public long LastClientTick { get; set; } = -1;
            public int LastStateSequence { get; set; } = -1;
            public DateTime LastStateAt { get; set; }
            public bool UsesClientState { get; set; }
            public int NextCheckpoint { get; set; }
            public bool IsEliminated { get; set; }
            public bool IsFinished { get; set; }
            public bool FinishGateCrossed { get; set; }
            public DateTime? DisconnectedAt { get; set; }
            public bool LeftEventPublished { get; set; }
            public bool ReturnedToLobby { get; set; }
        }

        public sealed class RoomStateSubscription : IDisposable
        {
            private readonly Channel<ResponsePacket> channel;
            private readonly Action dispose;
            private bool disposed;

            internal RoomStateSubscription(Channel<ResponsePacket> channel, Action dispose)
            {
                this.channel = channel;
                this.dispose = dispose;
            }

            public ChannelReader<ResponsePacket> Reader => channel.Reader;

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                dispose();
            }
        }
    }
}