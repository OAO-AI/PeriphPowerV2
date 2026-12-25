using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PeriphPower
{
    internal sealed partial class TrayApp : ApplicationContext
    {
        private void CheckLowBattery()
        {
            if (!settings.LowAlert) return;
            foreach (PowerDevice d in visibleDevices)
            {
                // No alerts for disconnected, candidate or frozen readings.
                if (!d.Connected || !d.LevelKnown || d.Charging || d.Candidate || d.Frozen)
                {
                    alerted.Remove(d.Id);
                    continue;
                }
                // Manual: the alert fires when the level is BELOW the threshold.
                if (d.Level < settings.Threshold)
                {
                    if (!alerted.Contains(d.Id))
                    {
                        alerted.Add(d.Id);
                        try
                        {
                            tray.ShowBalloonTip(5000, "外设电量偏低",
                                d.Name + " 剩余 " + d.Level + "%，建议及时充电。", ToolTipIcon.Warning);
                        }
                        catch (Exception) { }
                    }
                }
                else if (d.Level > settings.Threshold + 5)
                {
                    alerted.Remove(d.Id);
                }
            }
            // Drop any pending alert state for devices that are now hidden.
            HashSet<string> live = new HashSet<string>();
            foreach (PowerDevice d in visibleDevices) live.Add(d.Id);
            List<string> stale = new List<string>();
            foreach (string id in alerted) if (!live.Contains(id)) stale.Add(id);
            foreach (string id in stale) alerted.Remove(id);
        }

        /// <summary>
        /// A receiver that is present but silent most likely has a sleeping
        /// peripheral. Ask the user once to wake it so the passive listener
        /// can capture the heartbeat frame.
        /// </summary>
        private void CheckSleepPrompt()
        {
            bool anySleeping = false;
            string name = "";
            foreach (PowerDevice d in visibleDevices)
            {
                if (d.Bus != DeviceBus.UsbReceiver || d.Candidate) continue;
                if (!d.LevelKnown || d.Frozen)
                {
                    anySleeping = true;
                    name = d.Name;
                    break;
                }
            }
            if (!anySleeping) { sleepNotified = false; return; }
            if (sleepNotified) return;
            sleepNotified = true;
            try
            {
                tray.ShowBalloonTip(6000, "等待设备上报",
                    "已检测到 " + name + " 的接收器，但还没收到电量心跳。请唤醒设备后点击「立即刷新」。",
                    ToolTipIcon.Info);
            }
            catch (Exception) { }
        }
    }
}
