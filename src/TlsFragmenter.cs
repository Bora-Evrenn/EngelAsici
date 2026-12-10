using System;
using System.Collections.Generic;
using System.Text;
using EngelAsici.Enums;

namespace EngelAsici
{
    /// <summary>TLS ClientHello içinden çıkarılan bilgiler.</summary>
    public sealed class ClientHelloInfo
    {
        public bool IsTlsRecord;
        public bool IsClientHello;
        /// <summary>İlk kaydın payload uzunluğu (5 baytlık başlık hariç).</summary>
        public int RecordPayloadLength;
        /// <summary>Başlık + payload = toplam kayıt uzunluğu.</summary>
        public int TotalLength;
        /// <summary>SNI sunucu adının başladığı mutlak ofset (kayıt başlangıcından).</summary>
        public int SniOffset = -1;
        public int SniLength;
        public string Sni;

        public override string ToString()
        {
            if (!IsTlsRecord) return "TLS değil";
            if (!IsClientHello) return "TLS kaydı (ClientHello değil)";
            return string.Format("ClientHello {0} bayt, SNI={1} @ {2}+{3}",
                TotalLength, Sni == null ? "(yok)" : Sni, SniOffset, SniLength);
        }
    }

    /// <summary>Gönderilecek parçalar ve kısa açıklaması.</summary>
    public sealed class SplitPlan
    {
        public List<byte[]> Parts = new List<byte[]>();
        public string Description = "kapalı";
        public int CutOffset = -1;
        public bool IsRecordSplit;

        public int TotalBytes
        {
            get
            {
                int t = 0;
                foreach (byte[] p in Parts) t += p.Length;
                return t;
            }
        }
    }

    /// <summary>
    /// TLS ClientHello ayrıştırıcı ve parçalama planlayıcı.
    /// DPI atlatmanın kalbi: ClientHello tek TCP segmentinde gitmeyince,
    /// paket bazlı filtreler SNI alanını okuyamaz.
    /// </summary>
    public static partial class TlsFragmenter
    {
        public static ClientHelloInfo Parse(byte[] buf, int length)
        {
            ClientHelloInfo info = new ClientHelloInfo();
            if (buf == null || length < 6) return info;

            // ContentType 0x16 = Handshake, version 0x03 0x0x
            if (buf[0] != 0x16 || buf[1] != 0x03) return info;

            int recLen = (buf[3] << 8) | buf[4];
            if (recLen <= 0 || recLen > 16384) return info;

            info.IsTlsRecord = true;
            info.RecordPayloadLength = recLen;
            info.TotalLength = 5 + recLen;

            if (length < 9) return info;
            if (buf[5] != 0x01) return info;          // HandshakeType 0x01 = ClientHello
            info.IsClientHello = true;

            int hsLen = (buf[6] << 16) | (buf[7] << 8) | buf[8];
            if (hsLen <= 0 || hsLen > 0x00FFFF) return info;

            int end = Math.Min(info.TotalLength, length);
            int p = 9;

            p += 2 + 32;                        // client_version(2) + random(32)
            if (p >= end) return info;

            int sidLen = buf[p];                // session_id
            p += 1 + sidLen;
            if (p + 2 > end) return info;

            int csLen = (buf[p] << 8) | buf[p + 1];   // cipher_suites
            p += 2 + csLen;
            if (p + 1 > end) return info;

            int compLen = buf[p];               // compression_methods
            p += 1 + compLen;
            if (p + 2 > end) return info;

            int extLen = (buf[p] << 8) | buf[p + 1];  // extensions
            p += 2;
            int extEnd = Math.Min(p + extLen, end);

            while (p + 4 <= extEnd)
            {
                int type = (buf[p] << 8) | buf[p + 1];
                int len = (buf[p + 2] << 8) | buf[p + 3];
                int data = p + 4;
                if (data + len > extEnd) break;

                if (type == 0x0000) // server_name
                {
                    int listEnd = data + len;
                    int q = data + 2; // server_name_list uzunluğu
                    while (q + 3 <= listEnd)
                    {
                        int nameType = buf[q];
                        int nameLen = (buf[q + 1] << 8) | buf[q + 2];
                        int nameStart = q + 3;
                        if (nameStart + nameLen > listEnd) break;
                        if (nameType == 0)
                        {
                            info.SniOffset = nameStart;
                            info.SniLength = nameLen;
                            info.Sni = Encoding.ASCII.GetString(buf, nameStart, nameLen);
                            return info;
                        }
                        q = nameStart + nameLen;
                    }
                    return info;
                }
                p = data + len;
            }

            return info;
        }

        /// <summary>İlk payload için parçalama planı üretir.</summary>
        public static SplitPlan BuildPlan(SplitMode mode, int fixedPos, int fragments,
                                          byte[] payload, ClientHelloInfo info)
        {
            SplitPlan plan = new SplitPlan();
            if (payload == null || payload.Length == 0) return plan;
            if (fragments < 1) fragments = 1;

            if (mode == SplitMode.Off || payload.Length < 16)
            {
                plan.Parts.Add(payload);
                plan.Description = "kapalı (tek parça)";
                return plan;
            }

            int cut = ChooseCut(mode, fixedPos, payload, info);

            if (mode == SplitMode.Record && info != null && info.IsClientHello &&
                info.TotalLength <= payload.Length && cut > 5 && cut < info.TotalLength)
            {
                return BuildRecordSplit(payload, info, cut);
            }

            if (cut <= 0 || cut >= payload.Length)
            {
                plan.Parts.Add(payload);
                plan.Description = "kesme noktası geçersiz, tek parça";
                return plan;
            }

            plan.CutOffset = cut;

            if (fragments <= 2)
            {
                plan.Parts.Add(Slice(payload, 0, cut));
                plan.Parts.Add(Slice(payload, cut, payload.Length - cut));
                plan.Description = Describe(mode, cut, payload.Length, 2, info);
                return plan;
            }

            int chunk = payload.Length / fragments;
            if (chunk < 1) chunk = 1;
            int pos = 0;
            while (pos < payload.Length)
            {
                int size = Math.Min(chunk, payload.Length - pos);
                plan.Parts.Add(Slice(payload, pos, size));
                pos += size;
            }
            plan.Description = Describe(mode, cut, payload.Length, plan.Parts.Count, info);
            return plan;
        }

        private static string Describe(SplitMode mode, int cut, int totalCount, int parts, ClientHelloInfo info)
        {
            string where;
            switch (mode)
            {
                case SplitMode.Sni: where = "SNI ortası"; break;
                case SplitMode.SniEnd: where = "SNI sonu"; break;
                case SplitMode.Header: where = "kayıt başlığı"; break;
                default: where = "sabit konum"; break;
            }
            string sni = (info != null && !string.IsNullOrEmpty(info.Sni)) ? info.Sni : "-";
            return string.Format("{0} @ {1}/{2} bayt, SNI={3}, {4} parça",
                where, cut, totalCount, sni, parts);
        }

        private static int ChooseCut(SplitMode mode, int fixedPos, byte[] payload, ClientHelloInfo info)
        {
            int total = payload.Length;
            int cut;

            switch (mode)
            {
                case SplitMode.Sni:
                    if (info != null && info.SniOffset > 0 && info.SniLength > 1)
                        cut = info.SniOffset + info.SniLength / 2;
                    else
                        cut = fixedPos > 1 ? fixedPos : 3;
                    break;

                case SplitMode.SniEnd:
                    if (info != null && info.SniOffset > 0 && info.SniLength > 0)
                        cut = info.SniOffset + info.SniLength;
                    else
                        cut = fixedPos > 1 ? fixedPos : 3;
                    break;

                case SplitMode.Header:
                    cut = 5;
                    break;

                case SplitMode.Record:
                    if (info != null && info.IsClientHello && info.TotalLength < total)
                        total = info.TotalLength;
                    if (info != null && info.SniOffset > 0 && info.SniLength > 1)
                        cut = info.SniOffset + info.SniLength / 2;
                    else
                        cut = total / 2;
                    break;

                default: // Fixed
                    cut = fixedPos;
                    break;
            }

            if (cut < 1) cut = 1;
            if (cut > total - 1) cut = total - 1;
            return cut;
        }

        /// <summary>
        /// ClientHello'yu iki ayrı TLS kaydına böler (handshake mesajı iki kayıt
        /// arasında bölünür; TLS bunu destekler). Sunucu iki kaydı birleştirir.
        /// </summary>
        private static SplitPlan BuildRecordSplit(byte[] payload, ClientHelloInfo info, int cut)
        {
            SplitPlan plan = new SplitPlan();
            plan.IsRecordSplit = true;
            plan.CutOffset = cut;

            int limit = info.TotalLength;
            if (limit > payload.Length) limit = payload.Length;

            int firstPayload = cut - 5;          // ilk kaydın içeriği
            int secondPayload = limit - cut;     // ikinci kaydın içeriği

            byte[] part1 = new byte[5 + firstPayload];
            part1[0] = payload[0];
            part1[1] = payload[1];
            part1[2] = payload[2];
            part1[3] = (byte)((firstPayload >> 8) & 0xFF);
            part1[4] = (byte)(firstPayload & 0xFF);
            Array.Copy(payload, 5, part1, 5, firstPayload);

            byte[] part2 = new byte[5 + secondPayload];
            part2[0] = payload[0];
            part2[1] = payload[1];
            part2[2] = payload[2];
            part2[3] = (byte)((secondPayload >> 8) & 0xFF);
            part2[4] = (byte)(secondPayload & 0xFF);
            Array.Copy(payload, cut, part2, 5, secondPayload);

            plan.Parts.Add(part1);
            plan.Parts.Add(part2);

            if (payload.Length > limit)
                plan.Parts.Add(Slice(payload, limit, payload.Length - limit));

            string sni = string.IsNullOrEmpty(info.Sni) ? "-" : info.Sni;
            plan.Description = string.Format(
                "2 TLS kaydı @ {0} bayt (SNI={1}), içerik {2}+{3}",
                cut, sni, firstPayload, secondPayload);
            return plan;
        }

        public static byte[] Slice(byte[] src, int offset, int count)
        {
            byte[] dst = new byte[count];
            Array.Copy(src, offset, dst, 0, count);
            return dst;
        }

    }
}
