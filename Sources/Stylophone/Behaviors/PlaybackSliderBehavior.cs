using Microsoft.Xaml.Interactivity;
using Stylophone.Common.ViewModels;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Stylophone.Behaviors
{
    /// <summary>
    /// Special behavior that drives <see cref="PlaybackViewModelBase"/> instead of relying on function bindings.  
    /// (ie, this calls OnPlayingSliderMoving() and OnPlayingSliderChange() )  
    /// 
    /// The older method had issues with binding OnPlayerSliderChange to PointerCaptureLost, as that didnt handle keyboard input 
    /// and sent overzealous seekcurs when clicking anywhere else than the slider when it was in focus. 
    /// 
    /// </summary>
    internal class PlaybackSliderBehavior : Behavior<Slider>
    {
        private readonly PointerEventHandler _pointerPressedHandler;
        private bool _isLosingFocusSubscribed;

        public PlaybackSliderBehavior()
        {
            _pointerPressedHandler = new PointerEventHandler(OnPointerPressed);
        }

        private PlaybackViewModelBase ViewModel => AssociatedObject?.DataContext as PlaybackViewModelBase;

        protected override void OnAttached()
        {
            base.OnAttached();

            // PointerPressed is handled by the slider already
            AssociatedObject.AddHandler(UIElement.PointerPressedEvent, _pointerPressedHandler, true);
            AssociatedObject.PointerCaptureLost += OnPointerCaptureLost;
            // Listen to PreviewKeyDown as KeyDown is also handled/eaten by the slider
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
        }

        protected override void OnDetaching()
        {
            base.OnDetaching();

            AssociatedObject.RemoveHandler(UIElement.PointerPressedEvent, _pointerPressedHandler);
            AssociatedObject.PointerCaptureLost -= OnPointerCaptureLost;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            UnsubscribeLosingFocus();
        }

        private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!e.GetCurrentPoint(AssociatedObject).Properties.IsLeftButtonPressed)
                return;

            // Set the slider moving flag on the VM
            ViewModel?.OnPlayingSliderMoving();
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Only consider arrow keys and co, early return otherwise
            if (!IsSeekKey(e.OriginalKey))
                return;

            ViewModel?.OnPlayingSliderMoving();
            // Only sub to losing focus for keyboard moves, it's not needed for mouse/touch as we have PointerCaptureLost
            SubscribeLosingFocus();
        }

        private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e) => CommitSeek();
        private void OnLosingFocus(UIElement sender, LosingFocusEventArgs args) => CommitSeek();

        private void CommitSeek()
        {
            UnsubscribeLosingFocus();
            ViewModel?.OnPlayingSliderChange();
        }

        private void SubscribeLosingFocus()
        {
            if (_isLosingFocusSubscribed)
                return;

            _isLosingFocusSubscribed = true;
            AssociatedObject.LosingFocus += OnLosingFocus;
        }

        private void UnsubscribeLosingFocus()
        {
            if (!_isLosingFocusSubscribed)
                return;

            _isLosingFocusSubscribed = false;
            AssociatedObject.LosingFocus -= OnLosingFocus;
        }

        private bool IsSeekKey(VirtualKey key)
        {
            switch (key)
            {
                case VirtualKey.Left:
                case VirtualKey.Right:
                case VirtualKey.Up:
                case VirtualKey.Down:
                case VirtualKey.Home:
                case VirtualKey.End:
                case VirtualKey.PageUp:
                case VirtualKey.PageDown:
                    return true;

                // Xbox special, not actually tested yet. Gamepads should only handle the seekbar when the thumb is focused
                case VirtualKey.GamepadDPadLeft:
                case VirtualKey.GamepadDPadRight:
                case VirtualKey.GamepadDPadUp:
                case VirtualKey.GamepadDPadDown:
                case VirtualKey.GamepadLeftThumbstickLeft:
                case VirtualKey.GamepadLeftThumbstickRight:
                case VirtualKey.GamepadLeftThumbstickUp:
                case VirtualKey.GamepadLeftThumbstickDown:
                    return AssociatedObject.IsFocusEngaged;

                default:
                    return false;
            }
        }
    }
}
