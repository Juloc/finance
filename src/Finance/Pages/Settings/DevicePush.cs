using Base.Accounts;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Hosting;

namespace Finance.Pages;

/// <summary>
/// "Does this device get notifications?": where push can work at all (the rule of the base's account page: an address, a worker of the base, no own <c>sw.js</c>), and the two cookies of a device. The state of the
/// device itself only the browser knows (<c>DevicePush.js</c>).
/// </summary>
internal static class DevicePush
{
    /// <summary>What the script found last: "on" or "off". The line on Start stands there from the start when it says "off".</summary>
    public const string StateCookie = "fin_push";

    /// <summary>"0": the person has put the line on Start away on this device.</summary>
    public const string LineCookie = "fin_push_line";

    public const string Script = "p/DevicePush.js";

    public static bool Possible(PasskeySite site, BaseAppOptions options, IWebHostEnvironment env) => site.Available && options.Installable && !env.WebRootFileProvider.GetFileInfo("sw.js").Exists;

    /// <summary>A part that only the browser can decide on: hidden until it does, unless <paramref name="shown"/>.</summary>
    public static void Open(ref Html h, Tag tag, string when, bool shown)
    {
        h.Open(tag); h.Set(Attr.Data("when"), when); if (!shown) h.Flag(Attr.Hidden);
    }

    public static void Line(ref Html h, string when, string key, bool shown = false)
    {
        Open(ref h, Tag.P, when, shown); h.T(key); h.Close(Tag.P);
    }
}

/// <summary>On top of "Warnungen": whether this device gets notifications and, when not, what to do about it.</summary>
internal sealed class DeviceCard(bool possible) : IComponent
{
    public void Write(ref Html h)
    {
        IComponent body = possible ? new Piece(Body) : new Muted("notices.device.no_address");
        new Card("notices.device", body).Write(ref h);
    }

    private static void Body(ref Html h)
    {
        h.Use(DevicePush.Script);
        h.Open(Tag.Div); h.Set(Attr.Data("push-device"), "");
        DevicePush.Line(ref h, "on", "notices.device.on");
        DevicePush.Line(ref h, "off", "notices.device.off");
        DevicePush.Line(ref h, "denied", "notices.device.denied");
        DevicePush.Line(ref h, "home", "notices.device.home");
        DevicePush.Line(ref h, "nopush", "notices.device.nopush");
        DevicePush.Line(ref h, "insecure", "notices.device.insecure");
        DevicePush.Open(ref h, Tag.Div, "off on", true);
        new PushSwitch().Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>The quiet line under the first warnings on Start, only while this device gets none; <paramref name="shown"/>: the last look of this device said so.</summary>
internal sealed class StartDeviceLine(bool shown) : IComponent
{
    public const string Put = "noline";

    public void Write(ref Html h)
    {
        h.Use(DevicePush.Script);
        h.Open(Tag.Div); h.Set(Attr.Data("push-device"), "");
        DevicePush.Open(ref h, Tag.Div, "off denied home nopush insecure", shown);
        h.Open(Tag.Div); h.Class("cluster"u8);
        h.Open(Tag.A); h.Class("muted"u8); h.Set(Attr.Href, NoticeSettingsPage.Address); h.T("start.device_line"); h.Close(Tag.A);
        new Form("/", [new HiddenField("do", Put), new Button("start.device_line_drop", ButtonKind.Quiet) { Size = ButtonSize.Small }]) { Id = "sp-noline", Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
