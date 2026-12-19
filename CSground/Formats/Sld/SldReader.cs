namespace CSground.Formats.Sld;

/// <summary>Читатель бинарного формата модели грунта ЛИРА-ГРУНТ (*.sld).</summary>
public static class SldReader
{
    /// <summary>Читает документ SLD из файла.</summary>
    public static SoilDocument Read(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Read(stream);
    }

    /// <summary>Читает документ SLD из потока.</summary>
    public static SoilDocument Read(Stream stream)
    {
        using var reader = new MfcArchiveReader(stream);
        var doc = new SoilDocument();

        // 1. Сигнатура и версия
        doc.Header = reader.ReadCString();
        if (!doc.Header.StartsWith("Soil-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Некорректная сигнатура SLD: '{doc.Header}'. Ожидалось 'Soil-'.");

        doc.Version = reader.ReadUInt32();

        // 2. Глобальные параметры документа
        if (doc.Version > 0x1000022)
        {
            doc.LimitDepth = reader.ReadSingle();
            doc.F2 = reader.ReadSingle();
            int rawNorm = reader.ReadInt32();
            doc.NormativeCode = rawNorm - 0x41CA;
        }

        doc.P3e6 = reader.ReadSingle();
        doc.Lambda = reader.ReadSingle();
        doc.U1 = reader.ReadUInt32();
        doc.U2 = reader.ReadUInt32();
        doc.U3 = reader.ReadUInt32();
        doc.U4 = reader.ReadUInt32();
        doc.UShortVal = reader.ReadUInt16();

        // 3. Скважины
        int countDrills = reader.ReadInt32();
        for (int d = 0; d < countDrills; d++)
        {
            var drill = new Drill
            {
                Dw0 = reader.ReadInt32(),
                X = reader.ReadSingle(),
                Y = reader.ReadSingle(),
                ZMouth = reader.ReadSingle(),
                Depth = reader.ReadSingle(),
            };
            drill.Id = drill.Dw0;
            drill.Sk1 = reader.ReadInt32();
            drill.Fx = reader.ReadSingle();
            drill.Fy = reader.ReadSingle();
            drill.Sk2 = reader.ReadInt32();
            drill.Flag = reader.ReadByte();

            if (drill.Flag != 0)
                drill.FlagBytes = reader.ReadBytes(16);

            int countInter = reader.ReadInt32();
            for (int i = 0; i < countInter; i++)
            {
                var inter = new DrillInterface
                {
                    ElevationZ = reader.ReadSingle(),
                    F1 = reader.ReadSingle(),
                    IgeId = reader.ReadInt32(),
                    Flags = reader.ReadInt32()
                };
                int extraCnt = reader.ReadInt32();
                inter.ExtraCnt = extraCnt;
                for (int e = 0; e < extraCnt; e++)
                    inter.ExtraDwords.Add(reader.ReadInt32());
                drill.Interfaces.Add(inter);
            }

            int countStrata = reader.ReadInt32();
            for (int s = 0; s < countStrata; s++)
            {
                drill.Strata.Add(new DrillStratum
                {
                    IgeId = reader.ReadInt32(),
                    AbsoluteZ = reader.ReadSingle(),
                    CumulativeDepth = reader.ReadSingle(),
                    Thickness = reader.ReadSingle()
                });
            }

            drill.EndDword = reader.ReadInt32();
            doc.Drills.Add(drill);
        }

        // 4. Нагрузки и контуры фундаментов
        int countLoads = reader.ReadInt32();
        for (int l = 0; l < countLoads; l++)
        {
            var load = new SoilLoad
            {
                Id = reader.ReadInt32(),
                Pressure = reader.ReadSingle(),
                ZBase = reader.ReadSingle(),
                Flt0 = reader.ReadSingle(),
                Flt1 = reader.ReadSingle(),
                Flt2 = reader.ReadSingle(),
                Flt3 = reader.ReadSingle(),
                BaseX = reader.ReadSingle(),
                BaseY = reader.ReadSingle(),
                ShortVal = reader.ReadInt16(),
                U1 = reader.ReadUInt32()
            };
            load.Width = load.BaseX;
            load.Length = load.BaseY;

            if (doc.Version > 0x1000004)
                load.U2 = reader.ReadUInt32();
            if (doc.Version > 0x1000032)
            {
                load.U3 = reader.ReadUInt32();
                load.U4 = reader.ReadUInt32();
            }

            load.U5 = reader.ReadUInt32();
            load.FDwords[0] = reader.ReadUInt32();
            load.FDwords[1] = reader.ReadUInt32();
            load.FDwords[2] = reader.ReadUInt32();

            int ptsCount = reader.ReadInt32();
            for (int p = 0; p < ptsCount; p++)
            {
                float px = reader.ReadSingle();
                float py = reader.ReadSingle();
                load.Points.Add(new ContourPoint(px, py));
            }

            int subCount = reader.ReadInt32();
            for (int s = 0; s < subCount; s++)
                load.SubItems.Add(reader.ReadInt32());

            doc.Loads.Add(load);
        }

        // 5. Типы грунтов (ИГЭ)
        int countSoilTypes = reader.ReadInt32();
        for (int i = 0; i < countSoilTypes; i++)
        {
            int igeId = reader.ReadInt32();
            string name = reader.ReadCString();
            byte[] rawParams = reader.ReadBytes(56);

            doc.SoilTypes.Add(new SoilType
            {
                Id = igeId,
                Name = name,
                Color = (uint)BitConverter.ToInt32(rawParams, 4),
                E = BitConverter.ToSingle(rawParams, 28),
                Nu = BitConverter.ToSingle(rawParams, 32),
                Gamma = BitConverter.ToSingle(rawParams, 36),
                C = BitConverter.ToSingle(rawParams, 40),
                Phi = BitConverter.ToSingle(rawParams, 48),
                LimitPressure = BitConverter.ToSingle(rawParams, 52),
                RawParams = rawParams
            });
        }

        // 6. Сырой хвост (3D-триангуляция ЛИРА)
        if (reader.Position < reader.Length)
            doc.TrailingData = reader.ReadBytes((int)(reader.Length - reader.Position));

        return doc;
    }
}
