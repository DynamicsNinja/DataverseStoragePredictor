namespace DataverseStoragePredictor.Models
{
    public static class StorageMath
    {
        public static double? BytesPerRecord(double consumedBytes, long? recordCount)
        {
            if (recordCount == null || recordCount.Value <= 0) return null;
            return consumedBytes / recordCount.Value;
        }

        public static double? PredictedBytes(long? projectedRecords, double? bytesPerRecord)
        {
            if (projectedRecords == null || bytesPerRecord == null) return null;
            return projectedRecords.Value * bytesPerRecord.Value;
        }

        public static string FormatSize(double? bytes)
        {
            if (bytes == null) return "";
            double b = bytes.Value;
            if (b >= 1073741824d) return (b / 1073741824d).ToString("N2") + " GB";
            if (b >= 1048576d) return (b / 1048576d).ToString("N2") + " MB";
            if (b >= 1024d) return (b / 1024d).ToString("N2") + " KB";
            return b.ToString("N0") + " B";
        }
    }
}
