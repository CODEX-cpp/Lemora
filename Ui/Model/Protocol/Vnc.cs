using System;
using Newtonsoft.Json;
using Lemora.Model.Protocol.Base;
using Shawn.Utils;

namespace Lemora.Model.Protocol
{
    // ReSharper disable once InconsistentNaming
    public class VNC : ProtocolBaseWithAddressPortUserPwd
    {
        public enum EVncWindowResizeMode
        {
            Stretch = 0,
            Fixed = 1,
        }

        public static string ProtocolName = "VNC";
        public VNC() : base(ProtocolName, "VNC.V1", "VNC")
        {
            base.Port = "5900";
            base.UserName = "";
        }

        private EVncWindowResizeMode? _vncWindowResizeMode = EVncWindowResizeMode.Stretch;

        public EVncWindowResizeMode? VncWindowResizeMode
        {
            get => _vncWindowResizeMode;
            set => SetAndNotifyIfChanged(ref _vncWindowResizeMode, value);
        }

        public enum EVncQuality
        {
            /// <summary>starts at Low and moves one level up or down following the link, like RealVNC</summary>
            Auto = 0,
            /// <summary>level 2 of 5: 16 bit, JPEG 3</summary>
            Low = 1,
            /// <summary>level 5 of 5: full color, JPEG 8</summary>
            High = 2,
            /// <summary>level 1 of 5: 16 bit, JPEG 1 (the lightest). New values after the old ones: saved connections keep their meaning</summary>
            Minimum = 3,
            /// <summary>level 3 of 5: 16 bit, JPEG 6</summary>
            Medium = 4,
            /// <summary>level 4 of 5: full color, JPEG 5</summary>
            Good = 5,
        }

        private EVncQuality? _vncQuality = EVncQuality.Auto;   // default for all connections (including those saved without this value)

        public EVncQuality? VncQuality
        {
            get => _vncQuality;
            set => SetAndNotifyIfChanged(ref _vncQuality, value);
        }

        private string _keyOverrides = "";
        /// <summary>keys changed by hand for this connection only ("win=0;altTab=1", see KeyMap); the others follow the VNC defaults</summary>
        public string KeyOverrides
        {
            get => _keyOverrides;
            set => SetAndNotifyIfChanged(ref _keyOverrides, value ?? "");
        }

        public override bool IsOnlyOneInstance()
        {
            return true;
        }

        public override ProtocolBase? CreateFromJsonString(string jsonString)
        {
            try
            {
                return JsonConvert.DeserializeObject<VNC>(jsonString);
            }
            catch (Exception e)
            {
                SimpleLogHelper.Debug(e);
                return null;
            }
        }

        public override double GetListOrder()
        {
            return 1;
        }

        public override bool ShowUserNameInput()
        {
            return false;
        }

        public override bool ShowPasswordInput()
        {
            return true;
        }

        public override bool ShowPrivateKeyInput()
        {
            return false;
        }
    }
}