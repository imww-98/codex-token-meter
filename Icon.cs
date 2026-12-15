using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
class MeterIcon {
    public static void Main(){
        int[] sizes={16,20,24,32,40,48,64,96,128,256};
        using(var output=new BinaryWriter(File.Create("Meter.ico"))){
            output.Write((short)0);output.Write((short)1);output.Write((short)sizes.Length);
            int off=6+16*sizes.Length;
            var raw=new MemoryStream();
            foreach(int n in sizes){
                var stream=new MemoryStream();
                using(var b=new Bitmap(n,n,PixelFormat.Format32bppArgb)){
                    using(var g=Graphics.FromImage(b)){
                        g.SmoothingMode=SmoothingMode.AntiAlias;
                        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                        g.ScaleTransform(n/64f,n/64f);
                        using(var p=new GraphicsPath()){
                            p.AddArc(1,1,33,33,180,90);p.AddArc(30,1,33,33,270,90);
                            p.AddArc(30,30,33,33,0,90);p.AddArc(1,30,33,33,90,90);p.CloseFigure();
                            using(var bg=new LinearGradientBrush(new Rectangle(0,0,64,64),Color.FromArgb(31,75,73),Color.FromArgb(14,27,38),70f))g.FillPath(bg,p);
                            using(var edge=new Pen(Color.FromArgb(88,217,189),1.7f))g.DrawPath(edge,p);
                        }
                        using(var pen=new Pen(Color.FromArgb(100,247,200),n<=20?6.3f:5.3f)){
                            pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                            g.DrawLines(pen,new[]{new Point(10,34),new Point(18,34),new Point(26,15),new Point(36,48),new Point(45,26),new Point(48,34),new Point(54,34)});
                        }
                    }
                    b.Save(stream,ImageFormat.Png);
                }
                byte[] d=stream.ToArray();
                output.Write((byte)n);output.Write((byte)n);output.Write((short)0);output.Write((short)1);output.Write((short)32);
                output.Write(d.Length);output.Write(off);off+=d.Length;raw.Write(d,0,d.Length);
            }
            output.Write(raw.ToArray());
        }
    }
}
