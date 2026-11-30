using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Apache.Arrow;
using Apache.Arrow.Compression;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using OpenCV.Net;
using OpenEphys.Onix1.DataFrameWriter;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    public class DataFrameWriterTests
    {
        const int Channels = 12;
        const int SamplesPerFrame = 4;
        const int BatchSize = 2;

        // NB: Matches the Subsampled attribute of NeuropixelsV1DataFrame.LfpData
        const int LfpDivisor = 12;
        const int LfpSamplesPerFrame = 2;
        const int NeuropixelsSamplesPerFrame = LfpDivisor * LfpSamplesPerFrame;

        // Batches of buffered frames of the same size are built over the same combined Mat, which is replaced when the
        // size changes, and disposed with the writer. The file still holds the data of every batch, so each batch was
        // serialized before the next one overwrote the Mat.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BufferedWriter_ReusesCombinedMat_UntilBatchSizeChanges(bool enableCompression)
        {
            var frames = Enumerable.Range(0, 5).Select(CreateAnalogInputFrame).ToList();
            var fileName = Path.GetTempFileName();
            try
            {
                var combined = WriteFrames(fileName, typeof(AnalogInputDataFrame), frames, enableCompression, out var schema, out var buffers);

                Assert.Single(buffers);
                AssertReusedUntilBatchSizeChanges(combined, buffers);
                Assert.All(frames, frame => Assert.False(frame.AnalogData.IsClosed, "A frame's own Mat was disposed."));

                var written = ReadColumns(fileName, schema);
                Assert.Equal(frames.SelectMany(frame => frame.Clock).Select(value => (double)value), written["Clock"]);
                for (int channel = 0; channel < Channels; channel++)
                {
                    var expected = frames.SelectMany(frame => Enumerable.Range(0, SamplesPerFrame)
                        .Select(sample => GetSample(frame.AnalogData, channel, sample)));
                    Assert.Equal(expected, written[$"AnalogData{channel}"]);
                }
            }
            finally
            {
                File.Delete(fileName);
            }
        }

        // A subsampled Mat member is written as one run-end encoded column per row, each value repeated for the
        // primary-rate samples it spans. Its values are built over a reused combined Mat like any other Mat member, so
        // the file still holding the data of every batch shows each batch was serialized before the next overwrote it.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BufferedWriter_RunEndEncodesSubsampledMat(bool enableCompression)
        {
            var frames = Enumerable.Range(0, 5).Select(CreateNeuropixelsV1Frame).ToList();
            var fileName = Path.GetTempFileName();
            try
            {
                var combined = WriteFrames(fileName, typeof(NeuropixelsV1DataFrame), frames, enableCompression, out var schema, out var buffers);

                for (int channel = 0; channel < Channels; channel++)
                {
                    Assert.IsType<UInt16Type>(schema.GetFieldByName($"SpikeData{channel}").DataType);
                    var lfpType = Assert.IsType<RunEndEncodedType>(schema.GetFieldByName($"LfpData{channel}").DataType);
                    Assert.IsType<UInt16Type>(lfpType.ValuesDataType);
                }

                Assert.Equal(2, buffers.Count);
                AssertReusedUntilBatchSizeChanges(combined, buffers);
                Assert.All(frames, frame => Assert.False(frame.SpikeData.IsClosed, "A frame's own spike Mat was disposed."));
                Assert.All(frames, frame => Assert.False(frame.LfpData.IsClosed, "A frame's own LFP Mat was disposed."));

                var written = ReadColumns(fileName, schema);
                Assert.Equal(frames.SelectMany(frame => frame.Clock).Select(value => (double)value), written["Clock"]);
                Assert.Equal(frames.SelectMany(frame => frame.FrameCount).Select(value => (double)value), written["FrameCount"]);
                for (int channel = 0; channel < Channels; channel++)
                {
                    var expectedSpikes = frames.SelectMany(frame => Enumerable.Range(0, NeuropixelsSamplesPerFrame)
                        .Select(sample => GetSample(frame.SpikeData, channel, sample)));
                    Assert.Equal(expectedSpikes, written[$"SpikeData{channel}"]);

                    var expectedLfp = frames.SelectMany(frame => Enumerable.Range(0, NeuropixelsSamplesPerFrame)
                        .Select(sample => GetSample(frame.LfpData, channel, sample / LfpDivisor)));
                    Assert.Equal(expectedLfp, written[$"LfpData{channel}"]);
                }
            }
            finally
            {
                File.Delete(fileName);
            }
        }

        // Writes the frames in batches of BatchSize, the last one partial and written on dispose, and returns the
        // combined Mat of each buffer as it was after each batch was built.
        static List<Mat[]> WriteFrames<TFrame>(
            string fileName,
            Type frameType,
            IReadOnlyList<TFrame> frames,
            bool enableCompression,
            out Schema schema,
            out IReadOnlyList<MatBuffer> buffers) where TFrame : BufferedDataFrame
        {
            var fieldGroups = DataFrameWriterHelper.BuildFieldMappings(DataFrameWriterHelper.GetDataMembers(frameType), frames[0]);
            schema = DataFrameWriterHelper.BuildSchema(fieldGroups);
            var builder = RecordBatchExpressionFactory.CreateBuilder<BufferedDataFrame>(
                new BufferedDataFrameExpressionProvider(), frameType, fieldGroups);
            var matBuffers = builder.Resources.Select(resource => Assert.IsType<MatBuffer>(resource)).ToList();

            var combined = new List<Mat[]>();
            var recordingBuilder = new RecordBatchBuilder<BufferedDataFrame>((items, batchSchema) =>
            {
                var batch = builder.Build(items, batchSchema);
                combined.Add(matBuffers.Select(buffer => buffer.Mat).ToArray());
                return batch;
            }, builder);

            using (var writer = new ArrowBatchWriter<BufferedDataFrame>(fileName, schema, BatchSize, TimeSpan.FromHours(1), recordingBuilder, enableCompression))
            {
                foreach (var frame in frames)
                    writer.Write(frame);
            }

            buffers = matBuffers;
            return combined;
        }

        // NB: Expects five frames, so batches of two, two and one
        static void AssertReusedUntilBatchSizeChanges(List<Mat[]> combined, IReadOnlyList<MatBuffer> buffers)
        {
            Assert.Equal(3, combined.Count);
            for (int i = 0; i < buffers.Count; i++)
            {
                Assert.Same(combined[0][i], combined[1][i]);
                Assert.NotSame(combined[1][i], combined[2][i]);
                Assert.All(combined, mats => Assert.True(mats[i].IsClosed, "A combined Mat was not disposed."));
                Assert.Null(buffers[i].Mat);
            }
        }

        static AnalogInputDataFrame CreateAnalogInputFrame(int index)
        {
            var clock = CreateClock(index, SamplesPerFrame);
            var data = CreateData(index, SamplesPerFrame, Depth.F32, 0);
            return new AnalogInputDataFrame(clock, clock, data);
        }

        static NeuropixelsV1DataFrame CreateNeuropixelsV1Frame(int index)
        {
            var clock = CreateClock(index, NeuropixelsSamplesPerFrame);
            var frameCount = clock.Select(value => (int)value).ToArray();
            var spikeData = CreateData(index, NeuropixelsSamplesPerFrame, Depth.U16, 0);
            var lfpData = CreateData(index, LfpSamplesPerFrame, Depth.U16, 50);
            return new NeuropixelsV1DataFrame(clock, clock, frameCount, spikeData, lfpData);
        }

        static ulong[] CreateClock(int index, int samples) =>
            Enumerable.Range(0, samples).Select(sample => (ulong)(index * samples + sample)).ToArray();

        // NB: Every sample of every frame gets a distinct value, which fits in a ushort for up to 60 frames
        static Mat CreateData(int index, int samples, Depth depth, int offset)
        {
            var data = new Mat(Channels, samples, depth, 1);
            for (int channel = 0; channel < Channels; channel++)
                for (int sample = 0; sample < samples; sample++)
                    data.SetReal(channel, sample, 1000 * index + 80 * channel + offset + sample);
            return data;
        }

        static double GetSample(Mat data, int channel, int sample) => data.GetReal(channel, sample);

        static Dictionary<string, List<double>> ReadColumns(string fileName, Schema schema)
        {
            var columns = schema.FieldsList.ToDictionary(field => field.Name, _ => new List<double>());
            using var stream = File.OpenRead(fileName);
            using var reader = new ArrowFileReader(stream, new CompressionCodecFactory());
            RecordBatch batch;
            while ((batch = reader.ReadNextRecordBatch()) != null)
            {
                using (batch)
                {
                    foreach (var field in schema.FieldsList)
                        columns[field.Name].AddRange(ReadValues(batch.Column(field.Name)));
                }
            }

            return columns;
        }

        static IEnumerable<double> ReadValues(IArrowArray array) => array switch
        {
            UInt64Array values => values.Values.ToArray().Select(value => (double)value),
            Int32Array values => values.Values.ToArray().Select(value => (double)value),
            UInt16Array values => values.Values.ToArray().Select(value => (double)value),
            FloatArray values => values.Values.ToArray().Select(value => (double)value),
            RunEndEncodedArray values => ExpandRuns(values),
            _ => throw new NotSupportedException($"Unexpected array type '{array.GetType()}'.")
        };

        static IEnumerable<double> ExpandRuns(RunEndEncodedArray array)
        {
            var runEnds = Assert.IsType<Int32Array>(array.RunEnds);
            var values = ReadValues(array.Values).ToList();
            Assert.Equal(runEnds.Length, values.Count);

            var expanded = new List<double>();
            for (int run = 0; run < runEnds.Length; run++)
            {
                int end = runEnds.GetValue(run).Value;
                while (expanded.Count < end)
                    expanded.Add(values[run]);
            }

            Assert.Equal(array.Length, expanded.Count);
            return expanded;
        }
    }
}
