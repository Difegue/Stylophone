using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MpcNET.Commands.Playback;
using MpcNET.Commands.Playlist;
using MpcNET.Commands.Queue;
using MpcNET.Commands.Reflection;
using MpcNET.Commands.Status;
using Stylophone.Common.Interfaces;
using Stylophone.Common.Services;
using Stylophone.Localization.Strings;

namespace Stylophone.Common.ViewModels
{
    public partial class QueueViewModel : ViewModelBase
    {
        private NotifyCollectionChangedAction _previousAction;
        private int _oldId;

        // Held while the queue is being updated with changes from the server, see UpdateQueueAsync
        private readonly SemaphoreSlim _queueUpdateLock = new SemaphoreSlim(1, 1);

        private IDialogService _dialogService;
        private INotificationService _notificationService;
        private MPDConnectionService _mpdService;
        private TrackViewModelFactory _trackVmFactory;

        public QueueViewModel(IDialogService dialogService, INotificationService notificationService, IDispatcherService dispatcherService, MPDConnectionService mpdService, TrackViewModelFactory trackViewModelFactory) :
            base(dispatcherService)
        {
            _dialogService = dialogService;
            _notificationService = notificationService;
            _mpdService = mpdService;
            _trackVmFactory = trackViewModelFactory;

            _mpdService.QueueChanged += MPDConnectionService_QueueChanged;
            _mpdService.ConnectionChanged += MPDConnectionService_ConnectionChanged;

            if (_mpdService.IsConnected)
            {
                MPDConnectionService_ConnectionChanged(this, null);
            }

            Source.CollectionChanged += (s, e) => OnPropertyChanged(nameof(IsSourceEmpty));
        }

        public static new string GetHeader() => Resources.QueueHeader;
        public RangedObservableCollection<TrackViewModel> Source { get; } = new RangedObservableCollection<TrackViewModel>();
        public bool IsSourceEmpty => Source.Count == 0;

        [ObservableProperty]
        private int _playlistVersion;

        private bool IsSingleTrackSelected(object list)
        {
            // Cast the received __ComObject
            var selectedTracks = (IList<object>)list;

            return (selectedTracks?.Count == 1);
        }

        [RelayCommand(CanExecute = nameof(IsSingleTrackSelected))]
        private async Task PlayTrackAsync(object list)
        {
            // Cast the received __ComObject
            var selectedTracks = (IList<object>)list;

            if (selectedTracks?.Count > 0)
            {
                var trackVM = selectedTracks.First() as TrackViewModel;
                await _mpdService.SafelySendCommandAsync(new PlayIdCommand(trackVM.File.Id));
            }
        }

        [RelayCommand(CanExecute = nameof(IsSingleTrackSelected))]
        private void ViewAlbum(object list)
        {
            // Cast the received __ComObject
            var selectedTracks = (IList<object>)list;

            if (selectedTracks?.Count > 0)
            {
                var trackVM = selectedTracks.First() as TrackViewModel;
                trackVM.ViewAlbumCommand.Execute(trackVM.File);
            }
        }
        
        [RelayCommand]
        private async Task RemoveFromQueue(object list)
        {
            // Cast the received __ComObject
            var selectedTracks = (IList<object>)list;

            if (selectedTracks?.Count > 0)
            {
                var commandList = new CommandList();

                foreach (var f in selectedTracks)
                {
                    var trackVM = f as TrackViewModel;
                    commandList.Add(new DeleteIdCommand(trackVM.File.Id));
                }
                // The delete command is fired twice -- Make sure the deleted tracks are unselected to avoid sending a second DeleteIdCommand.
                selectedTracks.Clear();

                await _mpdService.SafelySendCommandAsync(commandList);
            }
        }

        [RelayCommand]
        private async Task AddToPlaylist(object list)
        {
            // Cast the received __ComObject
            var selectedTracks = (IList<object>)list;

            var playlistName = await _dialogService.ShowAddToPlaylistDialog();
            if (playlistName == null) return;

            if (selectedTracks?.Count > 0)
            {
                var commandList = new CommandList();

                foreach (var f in selectedTracks)
                {
                    var trackVM = f as TrackViewModel;
                    commandList.Add(new PlaylistAddCommand(playlistName, trackVM.File.Path));
                }

                var req = await _mpdService.SafelySendCommandAsync(commandList);

                if (req != null)
                    _notificationService.ShowInAppNotification(string.Format(Resources.NotificationAddedToPlaylist, playlistName));
            }
        }

        [RelayCommand]
        private async Task SaveQueue()
        {
            var playlistName = await _dialogService.ShowAddToPlaylistDialog(false);
            if (playlistName == null) return;

            var req = await _mpdService.SafelySendCommandAsync(new SaveCommand(playlistName));

            if (req != null)
                _notificationService.ShowInAppNotification(string.Format(Resources.NotificationAddedToPlaylist, playlistName));
        }


        [RelayCommand]
        private async Task ClearQueue()
        {
            await _mpdService.SafelySendCommandAsync(new ClearCommand());
        }

        /// <summary>
        /// This method is only fired if the source is changed outside of MPD Events.
        /// So basically, only for reordering right now!
        /// When reordering multiple items, the ListView sends events in a remove->add->remove->add fashion.
        /// </summary>
        private async void Source_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // iOS uses move
            if (e.Action == NotifyCollectionChangedAction.Move)
            {
                _oldId = e.OldItems.Count > 0 ? (e.OldItems[0] as TrackViewModel).File.Id : -1;
                await _mpdService.SafelySendCommandAsync(new MoveIdCommand(_oldId, e.NewStartingIndex));
                return;
            }

            if (e.Action == NotifyCollectionChangedAction.Add && _previousAction == NotifyCollectionChangedAction.Remove)
            {
                // One Remove->Add Pair means one MoveIdCommand
                _previousAction = NotifyCollectionChangedAction.Move;
                await _mpdService.SafelySendCommandAsync(new MoveIdCommand(_oldId, e.NewStartingIndex));
            }

            if (e.Action == NotifyCollectionChangedAction.Remove)
            {
                _previousAction = e.Action;
                _oldId = e.OldItems.Count > 0 ? (e.OldItems[0] as TrackViewModel).File.Id : -1;
            }
        }

        private void MPDConnectionService_ConnectionChanged(object sender, EventArgs e)
        {
            if (_mpdService.IsConnected)
                Task.Run(async () => await LoadInitialDataAsync());
            else
                _dispatcherService.ExecuteOnUIThreadAsync(() => Source.Clear());
        }
        private void MPDConnectionService_QueueChanged(object sender, EventArgs e) => _ = Task.Run(UpdateQueueAsync);

        /// <summary>
        /// Apply the changes made to the queue since our playlist version.
        /// Updates run one at a time: overlapping ones would all start from the same version and interleave their changes,
        /// and the first one to finish would listen to the collection again while the others still edit it, sending their edits to the server as moves.
        /// </summary>
        private async Task UpdateQueueAsync()
        {
            await _queueUpdateLock.WaitAsync();

            try
            {
                // Ask for a new status ourselves as the shared ConnectionService one might not be up to date yet
                var status = await _mpdService.SafelySendCommandAsync(new StatusCommand());
                var newVersion = status?.Playlist;

                // Update the queue only if playlist versions differ (an earlier update may have caught up already)
                if (newVersion == null || newVersion == PlaylistVersion)
                    return;

                var response = await _mpdService.SafelySendCommandAsync(new PlChangesCommand(PlaylistVersion));

                if (response == null)
                    return;

                Source.CollectionChanged -= Source_CollectionChanged;

                try
                {
                    // PlChanges gives the full list of files affected by the change.
                    foreach (var f in response)
                    {
                        var trackVm = Source.Where(tvm => tvm.File.Id == f.Id).FirstOrDefault();

                        // We might already be up to date
                        if (Source.IndexOf(trackVm) == f.Position)
                            continue;

                        // Nw track
                        if (trackVm == default)
                        {
                            trackVm = _trackVmFactory.GetTrackViewModel(f);
                        }
                        else await _dispatcherService.ExecuteOnUIThreadAsync(() =>
                        {
                            Source.Remove(trackVm);
                        });

                        await _dispatcherService.ExecuteOnUIThreadAsync(() =>
                        {
                            Source.Insert(f.Position, trackVm);
                        });
                    }

                    // To detect songs that were deleted at the end of the playlist, use playlistlength returned by status command.
                    // (If the queue was cleared, PlaylistLength is 0.)
                    var tracksToRemove = Source.Skip(status.PlaylistLength).ToList();

                    await _dispatcherService.ExecuteOnUIThreadAsync(() => {
                        Source.RemoveRange(tracksToRemove);
                    });
                }
                finally
                {
                    Source.CollectionChanged += Source_CollectionChanged;
                }

                // Update internal playlist version
                PlaylistVersion = newVersion.Value;
            }
            finally
            {
                _queueUpdateLock.Release();
            }
        }

        public async Task LoadInitialDataAsync()
        {
            // Let updates in progress finish first, or they'd apply their changes over the reloaded queue
            await _queueUpdateLock.WaitAsync();
            Source.CollectionChanged -= Source_CollectionChanged;

            try
            {
                // Get the playlist version before the queue: changes made in between come after it, so the next update applies them
                var status = await _mpdService.SafelySendCommandAsync(new StatusCommand());

                var tracks = new List<TrackViewModel>();
                var response = await _mpdService.SafelySendCommandAsync(new PlaylistInfoCommand());

                if (response != null)
                    foreach (var item in response)
                    {
                        var trackVm = _trackVmFactory.GetTrackViewModel(item);
                        tracks.Add(trackVm);
                    }

                await _dispatcherService.ExecuteOnUIThreadAsync(() =>
                {
                    Source.Clear();
                    if (tracks.Count > 0)
                        Source.AddRange(tracks);
                });

                // Set our internal playlist version
                if (status != null)
                    PlaylistVersion = status.Playlist;
            }
            finally
            {
                Source.CollectionChanged += Source_CollectionChanged;
                _queueUpdateLock.Release();
            }
        }
    }
}
