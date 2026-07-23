namespace DataverseStoragePredictor.Models
{
    public class TableStorageRow
    {
        /// <summary>Raw physical table name from the licensing API (e.g. "AnnotationBase").</summary>
        public string TableName { get; set; }
        public string LogicalName { get; set; }
        public string DisplayName { get; set; }
        public long? RecordCount { get; set; }
        public double ConsumedBytes { get; set; }
        public long? ProjectedRecords { get; set; }

        /// <summary>True = custom entity, false = out-of-box, null = unknown (not resolved to an entity).</summary>
        public bool? IsCustom { get; set; }

        /// <summary>Measured storage growth per month, from comparing stored snapshots (null = no history yet).</summary>
        public double? MonthlyGrowthBytes { get; set; }

        /// <summary>Measured record growth per month, from comparing stored snapshots.</summary>
        public double? MonthlyGrowthRecords { get; set; }

        /// <summary>Friendly label for the grid: "Display Name (logicalname)", falling back to logical or physical name.</summary>
        public string Label
        {
            get
            {
                if (!string.IsNullOrEmpty(DisplayName) && !string.IsNullOrEmpty(LogicalName))
                    return DisplayName + " (" + LogicalName + ")";
                if (!string.IsNullOrEmpty(LogicalName)) return LogicalName;
                return TableName;
            }
        }

        public double? BytesPerRecord
        {
            get { return StorageMath.BytesPerRecord(ConsumedBytes, RecordCount); }
        }

        public double? PredictedBytes
        {
            get { return StorageMath.PredictedBytes(ProjectedRecords, BytesPerRecord); }
        }
    }
}
