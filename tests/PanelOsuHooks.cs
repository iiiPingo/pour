using System;

namespace Pour
{
    // test seams on the panel: the osu! page lives in the module now, so the tests reach it through O
    partial class PourPanel
    {
        internal OsuUi O => (OsuUi)osu;
        internal bool HasOsuForTest => osu != null;
        internal int NavWForTest => NavW;
        internal int CollapsedNavWForTest => CollapsedNavW;
        internal int ExpandedNavWForTest => ExpandedNavW;
    }
}
