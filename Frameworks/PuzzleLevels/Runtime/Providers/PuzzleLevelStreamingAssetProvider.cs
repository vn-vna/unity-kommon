using System.Text;
using System;
using Com.Scheherazade.Common.AsyncResourceLoader;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Providers
{
    [CreateAssetMenu(
        fileName = "PuzzleLevelStreamingAssetProvider",
        menuName = "Scheherazade/Puzzle Levels/Providers/Streaming Assets"
    )]
    public sealed class PuzzleLevelStreamingAssetProvider :
        StreamingAssetProvider<TextAsset>,
        IAsyncResourceDataTypePolicy
    {
#if UNITY_EDITOR
        [Tooltip(
            "Format string for resolving PuzzleLevelId to a file path.\n"
            + "{id} = ResourceId (e.g. \"level_{id}.json\")")]
#endif
        [SerializeField]
        private string _pathFormat = "{id}";

        [SerializeField, Tooltip("Text preserves the legacy UTF8 provider behavior. Binary preserves raw file bytes without conversion.")]
        private DataType _dataType = DataType.Text;

        public string PathFormat => _pathFormat;
        public DataType ConfiguredDataType => _dataType;

        protected override TextAsset ConvertResource(byte[] data)
        {
            return _dataType == DataType.Binary
                ? new TextAsset(new ReadOnlySpan<byte>(data))
                : new TextAsset(Encoding.UTF8.GetString(data));
        }

        public override DataType GetDataType(IAsyncResourceId resourceId)
        {
            DataType catalogType = base.GetDataType(resourceId);
            return catalogType == DataType.Unknown ? _dataType : catalogType;
        }

        public bool SupportsDataType(DataType dataType)
        {
            return _dataType == DataType.Binary ? dataType == DataType.Binary : dataType is DataType.Unknown or DataType.Text;
        }
    }
}
