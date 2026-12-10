using System;
using System.Collections.Generic;
using System.Text;

namespace EngelAsici.Enums
{
    /// <summary>TLS ClientHello parçalama stratejisi.</summary>
    public enum SplitMode
    {
        /// <summary>Parçalama yok, düz proxy.</summary>
        Off = 0,
        /// <summary>Sunucu adı (SNI) alanının tam ortasından kes.</summary>
        Sni = 1,
        /// <summary>SNI alanının hemen sonundan kes.</summary>
        SniEnd = 2,
        /// <summary>TLS kayıt başlığından hemen sonra kes (5 bayt).</summary>
        Header = 3,
        /// <summary>Sabit bayt konumundan kes.</summary>
        Fixed = 4,
        /// <summary>ClientHello'yu iki ayrı TLS kaydına böl.</summary>
        Record = 5
    }
}
