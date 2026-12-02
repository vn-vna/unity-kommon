using System.Text;
using System;
using Com.Scheherazade.Common.AsyncResourceLoader;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Providers
{
    [CreateAssetMenu(
        fileName = "PuzzleLevelDownloadableProvider",
        menuName = "Scheherazade/Puzzle Levels/Providers/Downloadable"
    )]
    public sealed class PuzzleLevelDownloadableProvider :
        DownloadableResourceProvider<TextAsset>,
        IAsyncResourceDataTypePolicy
    {
        [SerializeField, Tooltip("Text preserves legacy UTF8 conversion. Binary preserves the original file bytes.")]
        private DataType _dataType = DataType.Text;

        public DataType ConfiguredDataType => _dataType;

        protected override TextAsset ConvertResource(byte[] data)
        {
            return _dataType == DataType.Binary ? new TextAsset(new ReadOnlySpan<byte>(data)) : new TextAsset(Encoding.UTF8.GetString(data));
        }

        public override DataType GetDataType(IAsyncResourceId resourceId)
        {
            DataType type = base.GetDataType(resourceId);
            return type == DataType.Unknown && !CatalogLoaded ? _dataType : type;
        }

        public bool SupportsDataType(DataType dataType)
        {
            return _dataType == DataType.Binary ? dataType == DataType.Binary : dataType is DataType.Unknown or DataType.Text;
        }
    }
}
