using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.SessionManager;

[Collection("LibraryManagerTests")]
public sealed class IdleStopPlayedItemTests : IDisposable
{
    private const long StalePositionTicks = 123456789L;

    private readonly ILibraryManager? _previousLibraryManager;

    public IdleStopPlayedItemTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;

        // Resolves the (empty) alternate versions of the episode when the stop propagates its played state
        BaseItem.LibraryManager = Mock.Of<ILibraryManager>();
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
    }

    /// <summary>
    /// An idle stop must not resurrect the resume point of an item the user already marked
    /// played: the session's last known position is stale relative to the mark-played.
    /// </summary>
    [Fact]
    public async Task CheckForIdlePlayback_SkipsStopWhenItemMarkedPlayed()
    {
        var user = new User("test", "default", "default");
        var episode = new Episode { Id = Guid.NewGuid() };
        var data = new UserItemData { Key = "episode", Played = true, PlaybackPositionTicks = 0 };
        var userDataManager = CreateUserDataManager(episode, data);

        await using var sessionManager = CreateSessionManager(userDataManager, user, out _);
        await CreateIdleSession(sessionManager, user, episode);

        InvokeCheckForIdlePlayback(sessionManager);

        // The idle stop never runs, so no stale position is written back.
        userDataManager.Verify(m => m.SaveUserData(It.IsAny<User>(), It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<UserDataSaveReason>(), It.IsAny<CancellationToken>()), Times.Never);
        userDataManager.Verify(m => m.UpdatePlayState(It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<long?>()), Times.Never);
    }

    /// <summary>
    /// An idle stop still runs for an item that is genuinely in progress.
    /// </summary>
    [Fact]
    public async Task CheckForIdlePlayback_StopsUnplayedItemAtLastPosition()
    {
        var user = new User("test", "default", "default");
        var episode = new Episode { Id = Guid.NewGuid() };
        var data = new UserItemData { Key = "episode", Played = false, PlaybackPositionTicks = 0 };
        var userDataManager = CreateUserDataManager(episode, data);

        await using var sessionManager = CreateSessionManager(userDataManager, user, out var playbackStopped);
        await CreateIdleSession(sessionManager, user, episode);

        InvokeCheckForIdlePlayback(sessionManager);
        await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // The idle stop proceeds: the last known position reaches the save path.
        userDataManager.Verify(m => m.UpdatePlayState(It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), StalePositionTicks), Times.Once);
        userDataManager.Verify(m => m.SaveUserData(It.IsAny<User>(), It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<UserDataSaveReason>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A re-watch that already saved a resume point is unaffected by the guard: the idle stop
    /// still runs for a played item with a position greater than zero.
    /// </summary>
    [Fact]
    public async Task CheckForIdlePlayback_StopsPlayedItemBeingRewatched()
    {
        var user = new User("test", "default", "default");
        var episode = new Episode { Id = Guid.NewGuid() };
        var data = new UserItemData { Key = "episode", Played = true, PlaybackPositionTicks = StalePositionTicks };
        var userDataManager = CreateUserDataManager(episode, data);

        await using var sessionManager = CreateSessionManager(userDataManager, user, out var playbackStopped);
        await CreateIdleSession(sessionManager, user, episode);

        InvokeCheckForIdlePlayback(sessionManager);
        await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        userDataManager.Verify(m => m.UpdatePlayState(It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), StalePositionTicks), Times.Once);
        userDataManager.Verify(m => m.SaveUserData(It.IsAny<User>(), It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<UserDataSaveReason>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static Mock<IUserDataManager> CreateUserDataManager(BaseItem item, UserItemData data)
    {
        var userDataManager = new Mock<IUserDataManager>();
        userDataManager
            .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
            .Returns(data);
        userDataManager
            .Setup(m => m.GetUserDataBatch(It.IsAny<IReadOnlyList<BaseItem>>(), It.IsAny<User>()))
            .Returns(new Dictionary<Guid, UserItemData> { [item.Id] = data });
        userDataManager
            .Setup(m => m.UpdatePlayState(It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<long?>()))
            .Returns(false);
        return userDataManager;
    }

    private static Emby.Server.Implementations.Session.SessionManager CreateSessionManager(
        Mock<IUserDataManager> userDataManager,
        User user,
        out TaskCompletionSource<PlaybackStopEventArgs> playbackStopped)
    {
        playbackStopped = new TaskCompletionSource<PlaybackStopEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventManager = new Mock<IEventManager>();
        eventManager
            .Setup(manager => manager.PublishAsync(It.IsAny<PlaybackStopEventArgs>()))
            .Callback<PlaybackStopEventArgs>(eventArgs => playbackStopped.TrySetResult(eventArgs))
            .Returns(Task.CompletedTask);

        var userManager = new Mock<IUserManager>();
        userManager
            .Setup(m => m.GetUserById(It.IsAny<Guid>()))
            .Returns(user);

        return new Emby.Server.Implementations.Session.SessionManager(
            NullLogger<Emby.Server.Implementations.Session.SessionManager>.Instance,
            eventManager.Object,
            userDataManager.Object,
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ILibraryManager>(),
            userManager.Object,
            Mock.Of<IMusicManager>(),
            Mock.Of<IDtoService>(),
            Mock.Of<IImageProcessor>(),
            Mock.Of<IServerApplicationHost>(),
            Mock.Of<IDeviceManager>(),
            Mock.Of<IMediaSourceManager>(),
            Mock.Of<IHostApplicationLifetime>());
    }

    private static async Task CreateIdleSession(
        Emby.Server.Implementations.Session.SessionManager sessionManager,
        User user,
        BaseItem item)
    {
        var session = await sessionManager.LogSessionActivity(
            "Test Client",
            "1.0.0",
            "test-device",
            "Test Device",
            "127.0.0.1",
            null);
        session.UserId = user.Id;
        session.NowPlayingItem = new BaseItemDto
        {
            Id = item.Id,
            Name = "Test Item"
        };
        session.FullNowPlayingItem = item;

        // Last client-reported position; the timer is stopped immediately so no automated
        // progress reports run.
        session.StartAutomaticProgress(new PlaybackProgressInfo
        {
            IsPaused = true,
            PositionTicks = StalePositionTicks
        });
        session.StopAutomaticProgress();
    }

    private static void InvokeCheckForIdlePlayback(Emby.Server.Implementations.Session.SessionManager sessionManager)
    {
        typeof(Emby.Server.Implementations.Session.SessionManager)
            .GetMethod("CheckForIdlePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(sessionManager, new object?[] { null });
    }
}
