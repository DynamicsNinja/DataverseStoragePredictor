namespace DataverseStoragePredictor.Models
{
    public class TableStorageRow
    {
        public string TableName { get; set; }
        public long? RecordCount { get; set; }
        public double ConsumedBytes { get; set; }
        public long? ProjectedRecords { get; set; }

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
