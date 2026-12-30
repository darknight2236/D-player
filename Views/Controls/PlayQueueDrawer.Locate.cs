namespace DPlayer.Views.Controls;

public partial class PlayQueueDrawer
{
    public void FlashNowPlayingCard()
        => LocateHighlightAnimator.PulseBorder(NowPlayingCardBorder);
}
