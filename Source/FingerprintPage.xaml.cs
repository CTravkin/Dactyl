using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Dactyl.ViewModels;

namespace Dactyl;

public partial class FingerprintPage : UserControl
{
    private MainViewModel? _vm;
    private byte _inspected;

    public FingerprintPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm != null) _vm.PropertyChanged -= Changed;
            _vm = e.NewValue as MainViewModel;
            if (_vm == null) return;
            _vm.PropertyChanged += Changed;
            Render();
        };
        Hands.Chosen += slot =>
        {
            if (_vm == null) return;
            if (!_vm.EnrolledFingers.Any(i => i.SubFactor == slot))
                _vm.EnrollCommand.Execute(slot);
            else
            {
                _inspected = _inspected == slot ? (byte)0 : slot;
                Render();
                if (_inspected != 0 && Cards.Children.Count > 0)
                    ((FrameworkElement)Cards.Children[0]).BringIntoView();
            }
        };
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.RemovingFinger):
                foreach (Border border in Cards.Children)
                {
                    var card = (FingerCard)border.Child;
                    ButtonProgress.SetIsActive(card.Remove, card.DataContext == _vm?.RemovingFinger);
                }
                break;
            case nameof(MainViewModel.Highlight):
                Highlight();
                break;
            case nameof(MainViewModel.ShowHands):
                Viewport.ScrollToTop();
                _inspected = 0;
                goto case "";
            case nameof(MainViewModel.CanEnroll):
                if (_vm?.HasEnrollmentList != true) _inspected = 0;
                goto case "";
            case "":
                Render();
                break;
        }
    }

    private void Render()
    {
        if (_vm == null) return;
        ViewSwitcher.Visibility = _vm.HasEnrollmentList && !_vm.HasEmptyEnrollmentList ? Visibility.Visible : Visibility.Collapsed;
        bool hands = _vm.HasEmptyEnrollmentList || (_vm.ShowHands && _vm.HasEnrollmentList);
        Drawing.Visibility = hands ? Visibility.Visible : Visibility.Collapsed;
        if (hands) Hands.Populate(_vm.EnrolledFingers, false, _vm.CanEnroll);
        Cards.Children.Clear();
        foreach (var item in _vm.EnrolledFingers.OrderByDescending(i => i.SubFactor == _inspected))
        {
            if (hands && item.SubFactor is >= 1 and <= 10 && item.SubFactor != _inspected) continue;
            var card = new FingerCard { DataContext = item, Tag = item.SubFactor };
            card.Remove.Visibility = _vm.CanRemove(item)
                ? Visibility.Visible : Visibility.Collapsed;
            card.Remove.Command = _vm.DeleteFingerCommand;
            ButtonProgress.SetIsActive(card.Remove, item == _vm.RemovingFinger);
            Cards.Children.Add(new Border
            {
                Style = (Style)FindResource("Card"), Padding = new Thickness(16, 9, 16, 9),
                Margin = new Thickness(0, hands || Cards.Children.Count > 0 ? 8 : 0, 0, 0), Child = card
            });
        }
        Highlight();
    }

    private void Highlight()
    {
        byte slot = _vm!.Highlight;
        Hands.Highlight(slot);
        if (slot is >= 1 and <= 10 && _vm.ShowHands) Drawing.BringIntoView();
        foreach (Border border in Cards.Children)
        {
            var card = (FingerCard)border.Child;
            bool active = (byte)card.Tag == slot && slot != 0;
            card.Print.Highlight(active);
            if (active) border.BringIntoView();
        }
    }
}
