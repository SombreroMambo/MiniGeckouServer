using System;
using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Windows.Forms;

namespace Mambo
{
    // v20.5: Timer tab: clock, stopwatch with laps, countdown. The Crashes tab notes the stopwatch time of each crash.
    public sealed partial class Form1
    {
        private Stopwatch tmStopwatch = new Stopwatch();
        private Label lblTmClock, lblTmDate, lblTmWatch, lblTmCount;
        private ListBox lstTmLaps;
        private NumericUpDown numTmMin, numTmSec;
        private Button btnTmStartStop, btnTmCountStart;
        private Timer tmrTm;
        private DateTime tmCountEnd = DateTime.MinValue;
        private TimeSpan tmCountLeft = TimeSpan.Zero;
        private bool tmCountRunning;
        private TimeSpan tmLastLap = TimeSpan.Zero;

        private static string TmFormat(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return (t.TotalHours >= 1 ? ((int)t.TotalHours).ToString() + ":" : "") + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") + "." + (t.Milliseconds / 10).ToString("00");
        }

        private TabPage TmBuildTab()
        {
            var page = new TabPage("Timer");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            page.Controls.Add(root);

            // left: clock + stopwatch + laps
            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            lblTmClock = new Label { AutoSize = true, Font = new Font("Consolas", 40f, FontStyle.Bold), Text = DateTime.Now.ToString("HH:mm:ss") };
            lblTmDate = new Label { AutoSize = true, Font = new Font("Segoe UI", 11f), Text = DateTime.Now.ToString("dddd d MMMM yyyy") };
            left.Controls.Add(lblTmClock);
            left.Controls.Add(lblTmDate);
            left.Controls.Add(new Label { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Text = "Stopwatch", Padding = new Padding(0, 16, 0, 0) });
            lblTmWatch = new Label { AutoSize = true, Font = new Font("Consolas", 34f, FontStyle.Bold), Text = TmFormat(TimeSpan.Zero) };
            left.Controls.Add(lblTmWatch);
            var swBar = new FlowLayoutPanel { AutoSize = true };
            btnTmStartStop = new Button { Text = "Start", Width = 90, Height = 32 };
            btnTmStartStop.Click += delegate { TmStartStop(); };
            Tip(btnTmStartStop, "Starts or stops the stopwatch. Start it when you start a test: a crash in the Crashes tab then shows the stopwatch time.");
            swBar.Controls.Add(btnTmStartStop);
            AddButton(swBar, "Lap", 70, TmLap, "Writes the current time in the list (for example 'it dropped here').");
            AddButton(swBar, "Reset", 70, TmReset, "Stopwatch back to 0 and empty list.");
            left.Controls.Add(swBar);
            lstTmLaps = new ListBox { Width = 360, Height = 200, Font = new Font("Consolas", 10f) };
            left.Controls.Add(lstTmLaps);
            root.Controls.Add(left, 0, 0);

            // right: countdown
            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            right.Controls.Add(new Label { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Text = "Countdown" });
            var set = new FlowLayoutPanel { AutoSize = true };
            set.Controls.Add(new Label { Text = "Minutes:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
            numTmMin = new NumericUpDown { Minimum = 0, Maximum = 999, Value = 1, Width = 60 };
            set.Controls.Add(numTmMin);
            set.Controls.Add(new Label { Text = "Seconds:", AutoSize = true, Padding = new Padding(6, 6, 0, 0) });
            numTmSec = new NumericUpDown { Minimum = 0, Maximum = 59, Value = 0, Width = 50 };
            set.Controls.Add(numTmSec);
            right.Controls.Add(set);
            lblTmCount = new Label { AutoSize = true, Font = new Font("Consolas", 34f, FontStyle.Bold), Text = "01:00.00" };
            right.Controls.Add(lblTmCount);
            var cdBar = new FlowLayoutPanel { AutoSize = true };
            btnTmCountStart = new Button { Text = "Start", Width = 90, Height = 32 };
            btnTmCountStart.Click += delegate { TmCountStartPause(); };
            Tip(btnTmCountStart, "Starts or pauses the countdown. You hear a sound at 0 (for example: spam for 1 minute).");
            cdBar.Controls.Add(btnTmCountStart);
            AddButton(cdBar, "Reset", 70, TmCountReset, "Back to the time you set.");
            right.Controls.Add(cdBar);
            var quick = new FlowLayoutPanel { AutoSize = true };
            foreach (int s in new[] { 10, 30, 60, 300 })
            {
                int secs = s;
                AddButton(quick, secs < 60 ? secs + " s" : (secs / 60) + " min", 60, delegate
                {
                    numTmMin.Value = secs / 60; numTmSec.Value = secs % 60; TmCountReset(); TmCountStartPause();
                }, "Sets this time and starts right away.");
            }
            right.Controls.Add(quick);
            root.Controls.Add(right, 1, 0);

            numTmMin.ValueChanged += delegate { if (!tmCountRunning) TmCountReset(); };
            numTmSec.ValueChanged += delegate { if (!tmCountRunning) TmCountReset(); };
            TmCountReset();

            tmrTm = new Timer { Interval = 50 };
            tmrTm.Tick += delegate { TmTick(); };
            tmrTm.Start();
            return page;
        }

        private void TmTick()
        {
            DateTime now = DateTime.Now;
            lblTmClock.Text = now.ToString("HH:mm:ss");
            lblTmDate.Text = now.ToString("dddd d MMMM yyyy");
            lblTmWatch.Text = TmFormat(tmStopwatch.Elapsed);
            if (tmCountRunning)
            {
                TimeSpan left = tmCountEnd - now;
                if (left <= TimeSpan.Zero)
                {
                    tmCountRunning = false;
                    tmCountLeft = TimeSpan.Zero;
                    btnTmCountStart.Text = "Start";
                    lblTmCount.Text = TmFormat(TimeSpan.Zero);
                    SystemSounds.Asterisk.Play();
                    Log("Countdown done (" + numTmMin.Value + " min " + numTmSec.Value + " s).");
                }
                else lblTmCount.Text = TmFormat(left);
            }
        }

        private void TmStartStop()
        {
            if (tmStopwatch.IsRunning) { tmStopwatch.Stop(); btnTmStartStop.Text = "Start"; lstTmLaps.Items.Insert(0, "Stop   " + TmFormat(tmStopwatch.Elapsed) + "   (" + DateTime.Now.ToString("HH:mm:ss") + ")"); }
            else { tmStopwatch.Start(); btnTmStartStop.Text = "Stop"; lstTmLaps.Items.Insert(0, "Start  " + TmFormat(tmStopwatch.Elapsed) + "   (" + DateTime.Now.ToString("HH:mm:ss") + ")"); }
        }

        private void TmLap()
        {
            TimeSpan now = tmStopwatch.Elapsed;
            lstTmLaps.Items.Insert(0, "Lap " + (lstTmLaps.Items.Count + 1).ToString().PadRight(3) + TmFormat(now) + "   +" + TmFormat(now - tmLastLap) + "   (" + DateTime.Now.ToString("HH:mm:ss") + ")");
            tmLastLap = now;
        }

        private void TmReset()
        {
            tmStopwatch.Reset();
            btnTmStartStop.Text = "Start";
            lstTmLaps.Items.Clear();
            tmLastLap = TimeSpan.Zero;
            lblTmWatch.Text = TmFormat(TimeSpan.Zero);
        }

        private void TmCountStartPause()
        {
            if (tmCountRunning)
            {
                tmCountLeft = tmCountEnd - DateTime.Now;
                tmCountRunning = false;
                btnTmCountStart.Text = "Start";
                return;
            }
            if (tmCountLeft <= TimeSpan.Zero) TmCountReset();
            if (tmCountLeft <= TimeSpan.Zero) return;
            tmCountEnd = DateTime.Now + tmCountLeft;
            tmCountRunning = true;
            btnTmCountStart.Text = "Pause";
        }

        private void TmCountReset()
        {
            tmCountRunning = false;
            if (btnTmCountStart != null) btnTmCountStart.Text = "Start";
            tmCountLeft = TimeSpan.FromSeconds((int)numTmMin.Value * 60 + (int)numTmSec.Value);
            if (lblTmCount != null) lblTmCount.Text = TmFormat(tmCountLeft);
        }
    }
}
