using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

internal static class SampleIcons
{
    internal sealed class Entry
    {
        internal readonly string Id, Name, Group;
        internal readonly Color Ink;
        internal Entry(string id,string name,string group,Color ink) { Id=id; Name=name; Group=group; Ink=ink; }
    }

    private static readonly Color Blue = Color.FromArgb(135,189,255), Purple = Color.FromArgb(197,172,255),
        Green = Color.FromArgb(113,221,198), Peach = Color.FromArgb(255,188,151);
    internal static readonly Entry[] All = {
        new Entry("replay-folder","リプレイフォルダー","フォルダー",Peach),
        new Entry("editing-folder","動画編集フォルダー","フォルダー",Blue),
        new Entry("ae-selection","AE 選択ツール","After Effects",Purple),
        new Entry("ae-shape","AE 図形ツール","After Effects",Purple),
        new Entry("ae-pen","AE ペンツール","After Effects",Purple),
        new Entry("ae-comp-settings","AE コンポジション設定","After Effects",Purple),
        new Entry("ae-adjustment","AE 新規調整レイヤー","After Effects",Purple),
        new Entry("ae-frames","AE フレーム間移動","ノブ",Purple),
        new Entry("ae-markers","AE マーカー間移動","ノブ",Purple),
        new Entry("ae-keyframes","AE キーフレーム間移動","ノブ",Purple),
        new Entry("ae-markers-keyframes","AE マーカー・キーフレーム間移動","ノブ",Purple),
        new Entry("dial-zoom","ズーム","ノブ",Blue),
        new Entry("dial-scroll","スクロール","ノブ",Green),
        new Entry("dial-volume","音量","ノブ",Green),
        new Entry("save","保存","汎用",Blue),
        new Entry("undo","取り消し","汎用",Blue),
        new Entry("redo","やり直し","汎用",Blue),
        new Entry("cut","カット","汎用",Peach),
        new Entry("export","書き出し","汎用",Blue),
        new Entry("camera","スクリーンショット","汎用",Peach),
        new Entry("play","再生","汎用",Green),
        new Entry("microphone","マイク","汎用",Green),
        new Entry("lock","ロック","汎用",Blue),
        new Entry("star","お気に入り","汎用",Peach),
        new Entry("clock","タイマー","汎用",Green)
    };

    private static readonly ConcurrentDictionary<string,string> Art = new ConcurrentDictionary<string,string>();
    internal static Entry Find(string id) { return id == null ? null : All.FirstOrDefault(icon => icon.Id == id); }

    internal static string ImageData(Entry entry,bool strip)
    {
        if (entry == null) return null;
        return Art.GetOrAdd(entry.Id+(strip ? ":strip" : ":key"),_ => {
            int width = strip ? 176 : 112;
            using (var bitmap = new Bitmap(width,112,PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(bitmap))
            using (var stream = new MemoryStream())
            {
                g.Clear(Color.FromArgb(23,27,38));
                Draw(g,entry,new RectangleF((width-91)/2f,10.5f,91,91));
                bitmap.Save(stream,ImageFormat.Png);
                return Convert.ToBase64String(stream.ToArray());
            }
        });
    }

    internal static void Draw(Graphics g,Entry icon,RectangleF box)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(box.X,box.Y);
            g.ScaleTransform(box.Width/32f,box.Height/32f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(icon.Ink,2.1f) { StartCap=LineCap.Round, EndCap=LineCap.Round, LineJoin=LineJoin.Round })
            {
                switch (icon.Id)
                {
                    case "replay-folder":
                        Folder(g,p);
                        g.DrawArc(p,12,14,10,9,-145,285);
                        ActionIcons.Path(g,p,11,14,11,18,15,18);
                        break;
                    case "editing-folder":
                        Folder(g,p);
                        ActionIcons.Path(g,p,13,15,21,18.8f,13,22,13,15);
                        break;
                    case "ae-selection":
                        ActionIcons.Path(g,p,7,4,25,18,17,18,19,25,15,27,12,20,7,24,7,4);
                        break;
                    case "ae-shape":
                        ActionIcons.Shape(g,p,5,6,14,14,2);
                        g.DrawArc(p,13,13,14,14,-60,220);
                        break;
                    case "ae-pen":
                        ActionIcons.Path(g,p,5,27,10,13,19,11,21,4,28,11,21,14,19,22,5,27,14,18);
                        g.DrawEllipse(p,13,16,3,3);
                        break;
                    case "ae-comp-settings":
                        ActionIcons.Shape(g,p,4,5,24,22,3);
                        ActionIcons.Path(g,p,8,12,24,12);
                        ActionIcons.Path(g,p,8,20,24,20);
                        g.DrawLine(p,13,9,13,15);
                        g.DrawLine(p,20,17,20,23);
                        break;
                    case "ae-adjustment":
                        ActionIcons.Path(g,p,5,16,15,23,25,16);
                        ActionIcons.Path(g,p,5,22,15,29,25,22);
                        ActionIcons.Path(g,p,9,13,15,17,21,13);
                        ActionIcons.Path(g,p,15,5,15,13);
                        ActionIcons.Path(g,p,11,9,19,9);
                        break;
                    case "ae-frames":
                        ActionIcons.Shape(g,p,5,7,22,18,2);
                        ActionIcons.Path(g,p,11,7,11,25);
                        ActionIcons.Path(g,p,21,7,21,25);
                        ActionIcons.Path(g,p,16,12,16,20);
                        break;
                    case "ae-markers":
                        ActionIcons.Path(g,p,5,9,13,9,13,17,9,21,5,17,5,9);
                        ActionIcons.Path(g,p,19,9,27,9,27,17,23,21,19,17,19,9);
                        g.DrawLine(p,5,25,27,25);
                        break;
                    case "ae-keyframes":
                        Diamond(g,p,9);
                        Diamond(g,p,23);
                        break;
                    case "ae-markers-keyframes":
                        ActionIcons.Path(g,p,5,9,13,9,13,17,9,21,5,17,5,9);
                        Diamond(g,p,23);
                        g.DrawLine(p,5,25,27,25);
                        break;
                    case "dial-zoom":
                        g.DrawEllipse(p,5,5,17,17); g.DrawLine(p,19,19,27,27);
                        g.DrawLine(p,10,13.5f,17,13.5f); g.DrawLine(p,13.5f,10,13.5f,17);
                        break;
                    case "dial-scroll":
                        ActionIcons.Shape(g,p,8,4,16,24,7);
                        ActionIcons.Path(g,p,13,13,16,10,19,13);
                        ActionIcons.Path(g,p,13,19,16,22,19,19);
                        break;
                    case "dial-volume": DrawAction(g,icon,ActionKind.SystemVolume,""); break;
                    case "save":
                        ActionIcons.Path(g,p,5,5,22,5,27,10,27,27,5,27,5,5);
                        ActionIcons.Shape(g,p,10,18,12,9,1);
                        ActionIcons.Path(g,p,10,5,10,12,20,12,20,5);
                        break;
                    case "undo":
                    case "redo":
                        if (icon.Id == "redo") { g.TranslateTransform(32,0); g.ScaleTransform(-1,1); }
                        ActionIcons.Path(g,p,12,6,5,13,12,20);
                        using (var curve = new GraphicsPath())
                        { curve.AddBezier(6,13,22,13,27,10,27,24); g.DrawPath(p,curve); }
                        break;
                    case "cut":
                        g.DrawEllipse(p,5,18,8,8); g.DrawEllipse(p,19,18,8,8);
                        ActionIcons.Path(g,p,11,19,24,5);
                        ActionIcons.Path(g,p,21,19,8,5);
                        break;
                    case "export":
                        ActionIcons.Path(g,p,5,19,5,27,27,27,27,19);
                        ActionIcons.Path(g,p,16,21,16,4);
                        ActionIcons.Path(g,p,9,11,16,4,23,11);
                        break;
                    case "camera": DrawAction(g,icon,ActionKind.ObsScreenshot,""); break;
                    case "play": DrawAction(g,icon,ActionKind.Media,"PLAY"); break;
                    case "microphone": DrawAction(g,icon,ActionKind.DiscordRpcMic,""); break;
                    case "lock":
                        ActionIcons.Shape(g,p,6,14,20,13,3);
                        g.DrawArc(p,10,5,12,13,180,180); g.DrawLine(p,10,12,10,14); g.DrawLine(p,22,12,22,14);
                        g.DrawLine(p,16,19,16,22);
                        break;
                    case "star":
                        ActionIcons.Path(g,p,16,4,20,12,28,13,22,19,24,27,16,23,8,27,10,19,4,13,12,12,16,4);
                        break;
                    case "clock":
                        g.DrawEllipse(p,5,5,22,22);
                        ActionIcons.Path(g,p,16,10,16,16,21,19);
                        break;
                }
            }
        }
        finally { g.Restore(state); }
    }

    private static void DrawAction(Graphics g,Entry icon,ActionKind action,string variant)
    { ActionIcons.DrawGlyph(g,action,variant,new RectangleF(0,0,32,32),icon.Ink); }

    private static void Folder(Graphics g,Pen p)
    { ActionIcons.Path(g,p,4,25,4,8,12,8,15,11,28,11,28,25,4,25); }

    private static void Diamond(Graphics g,Pen p,int x)
    { ActionIcons.Path(g,p,x,8,x+6,16,x,24,x-6,16,x,8); }
}
