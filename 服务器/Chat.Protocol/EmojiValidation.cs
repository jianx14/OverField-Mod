using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
namespace Chat.Protocol
{
    /// <summary>Bounded image validation shared by server, transport and module. No native image decoder required.</summary>
    public static class EmojiValidation
    {
        public const int MaxBytes=131072;
        public static string Hash(byte[] data) { using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant(); }
        public static bool TryValidate(byte[] data,out string error)
        {
            error="Expected PNG/JPEG, 1..512 pixels on each axis, 1..128KiB";
            if(data==null || data.Length==0 || data.Length>MaxBytes) return false;
            try { if(Png(data) || Jpeg(data)) { error=""; return true; } } catch(Exception e) when(e is InvalidDataException || e is IOException || e is ArgumentException || e is OverflowException) { }
            return false;
        }
        private static int U32(byte[] b,int p) => checked((int)((uint)b[p]<<24 | (uint)b[p+1]<<16 | (uint)b[p+2]<<8 | b[p+3]));
        private static bool Png(byte[] b)
        {
            byte[] magic={137,80,78,71,13,10,26,10};
            if(b.Length<45) return false;
            for(int i=0;i<8;i++) if(b[i]!=magic[i]) return false;
            int pos=8,w=0,h=0,depth=0,color=0,interlace=0; bool header=false,end=false,idat=false,palette=false,dataEnded=false;
            using(var compressed=new MemoryStream())
            {
                while(pos<=b.Length-12)
                {
                    int n=U32(b,pos); if(n>b.Length-pos-12) return false;
                    string type=Encoding.ASCII.GetString(b,pos+4,4);
                    uint crc=0xffffffff;
                    for(int i=pos+4;i<pos+8+n;i++) { crc^=b[i]; for(int bit=0;bit<8;bit++) crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0); }
                    uint stored=(uint)b[pos+8+n]<<24 | (uint)b[pos+9+n]<<16 | (uint)b[pos+10+n]<<8 | b[pos+11+n];
                    if((crc^0xffffffff)!=stored) return false;
                    if(!header && type!="IHDR") return false;
                    if(type=="IHDR")
                    {
                        if(header || n!=13) return false;
                        header=true; w=U32(b,pos+8); h=U32(b,pos+12); depth=b[pos+16]; color=b[pos+17]; interlace=b[pos+20];
                        if(w<1 || w>512 || h<1 || h>512 || b[pos+18]!=0 || b[pos+19]!=0 || interlace>1) return false;
                        if(color==0 ? !(depth==1||depth==2||depth==4||depth==8||depth==16) : color==3 ? !(depth==1||depth==2||depth==4||depth==8) : !(color==2||color==4||color==6) || !(depth==8||depth==16)) return false;
                    }
                    else if(type=="PLTE") { if(idat || palette || n<3 || n>768 || n%3!=0) return false; palette=true; }
                    else if(type=="IDAT") { if(dataEnded || color==3&&!palette) return false; idat=true; compressed.Write(b,pos+8,n); }
                    else if(type=="IEND") { if(n!=0 || !idat || pos+12!=b.Length) return false; end=true; break; }
                    else { if(idat) dataEnded=true; if((b[pos+4]&32)==0) return false; }
                    pos+=n+12;
                }
                if(!end || compressed.Length<6) return false;
                byte[] z=compressed.ToArray(); if((z[0]&15)!=8 || ((z[0]<<8)+z[1])%31!=0 || (z[1]&32)!=0) return false;
                int channels=color==0||color==3?1:color==2?3:color==4?2:4;
                uint a=1,adlerB=0;
                using(var input=new MemoryStream(z,2,z.Length-6)) using(var inflate=new DeflateStream(input,CompressionMode.Decompress))
                {
                    int[] xs=interlace==0?new[]{0}:new[]{0,4,0,2,0,1,0}, ys=interlace==0?new[]{0}:new[]{0,0,4,0,2,0,1};
                    int[] dx=interlace==0?new[]{1}:new[]{8,8,4,4,2,2,1}, dy=interlace==0?new[]{1}:new[]{8,8,8,4,4,2,2};
                    for(int pass=0;pass<xs.Length;pass++)
                    {
                        int pw=(w-xs[pass]+dx[pass]-1)/dx[pass], ph=(h-ys[pass]+dy[pass]-1)/dy[pass];
                        if(pw<=0 || ph<=0) continue;
                        int row=(pw*channels*depth+7)/8;
                        for(int y=0;y<ph;y++) for(int x=0;x<=row;x++)
                        { int v=inflate.ReadByte(); if(v<0 || x==0&&v>4) return false; a=(a+(uint)v)%65521; adlerB=(adlerB+a)%65521; }
                    }
                    if(inflate.ReadByte()!=-1) return false;
                }
                int t=z.Length-4; uint expected=(uint)z[t]<<24|(uint)z[t+1]<<16|(uint)z[t+2]<<8|z[t+3];
                return (adlerB<<16|a)==expected;
            }
        }
        private static bool Jpeg(byte[] b)
        {
            if(b.Length<16 || b[0]!=255 || b[1]!=216) return false;
            int p=2; bool frame=false,scan=false,entropy=false,quant=false,huffman=false,scanData=false;
            while(p<b.Length)
            {
                if(b[p++]!=255) { if(entropy) { scanData=true; continue; } return false; }
                while(p<b.Length && b[p]==255) p++;
                if(p>=b.Length) return false;
                int marker=b[p++];
                if(marker==0) { if(entropy) continue; return false; }
                if(marker>=208&&marker<=215) { if(entropy) continue; return false; }
                if(marker==217) return frame&&scan&&scanData&&quant&&huffman&&p==b.Length;
                entropy=false;
                if(p+2>b.Length) return false;
                int n=b[p]*256+b[p+1]; if(n<2 || n>b.Length-p) return false;
                if(marker==192 || marker==193 || marker==194)
                {
                    if(frame || n<8 || b[p+2]!=8) return false;
                    int h=b[p+3]*256+b[p+4],w=b[p+5]*256+b[p+6],c=b[p+7];
                    if(w<1||w>512||h<1||h>512 || (c!=1&&c!=3) || n!=8+3*c) return false;
                    frame=true;
                }
                else if(marker==219)
                {
                    int q=p+2; while(q<p+n) { int info=b[q++]; if((info&15)>3 || (info>>4)>1) return false; q+=64*((info>>4)+1); }
                    if(q!=p+n) return false; quant=true;
                }
                else if(marker==196)
                {
                    int q=p+2; while(q<p+n) { if(q+17>p+n) return false; int info=b[q++]; if((info&15)>3 || (info>>4)>1) return false; int count=0; for(int i=0;i<16;i++) count+=b[q++]; if(count==0 || count>256) return false; q+=count; }
                    if(q!=p+n) return false; huffman=true;
                }
                else if(marker==218) { if(!frame || !quant || !huffman || n<6 || b[p+2]<1 || b[p+2]>3 || n!=6+2*b[p+2]) return false; scan=true; entropy=true; }
                else if(marker>=192&&marker<=207 && marker!=196) return false;
                p+=n;
            }
            return false;
        }
    }
}
