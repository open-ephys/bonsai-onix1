using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    public class NeuropixelsV2ProbeGroupTests
    {
        const int ChannelCount = 384;
        const int ElectrodesPerShank = 1280;

        static NeuropixelsV2ProbeGroup SingleShank() => TestFixtures.SingleShankNp2();

        static NeuropixelsV2ProbeGroup QuadShank() => TestFixtures.QuadShankNp2();

        #region Reference channel mappings

        // The 1- and 4-shank channel mappings, written out case by case as the separate single- and
        // quad-shank probe group classes had them, to check the general mapping in NeuropixelsV2ProbeGroup.

        const int SingleShankElectrodesPerBlock = 32;
        const int SingleShankElectrodesPerRow = 2;

        static int LegacySingleShankGetChannel(int contactIndex)
        {
            int bank = contactIndex / ChannelCount;
            int bankIndex = contactIndex % ChannelCount;
            int block = bankIndex / SingleShankElectrodesPerBlock;
            int row = bankIndex % SingleShankElectrodesPerBlock / SingleShankElectrodesPerRow;
            int columnIndex = contactIndex % 2;
            return LegacyGetSingleShankChannelNumber(bank, block, row, columnIndex);
        }

        static int LegacyGetSingleShankChannelNumber(int bank, int block, int row, int columnIndex)
        {
            const int HalfBlock = 16;
            return (bank, columnIndex) switch
            {
                (0, 0) => row * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock,
                (0, 1) => row * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock + 1,
                (1, 0) => (row * 7 % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock,
                (1, 1) => ((row * 7 + 4) % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock + 1,
                (2, 0) => (row * 5 % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock,
                (2, 1) => ((row * 5 + 8) % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock + 1,
                (3, 0) => (row * 3 % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock,
                (3, 1) => ((row * 3 + 12) % HalfBlock) * SingleShankElectrodesPerRow + block * SingleShankElectrodesPerBlock + 1,
                _ => throw new NotImplementedException()
            };
        }

        const int QuadShankElectrodesPerBlock = 48;

        static int LegacyQuadShankGetChannel(int contactIndex)
        {
            int intra = contactIndex % ElectrodesPerShank;
            int shank = contactIndex / ElectrodesPerShank;
            int block = (intra % ChannelCount) / QuadShankElectrodesPerBlock;
            int blockIndex = intra % QuadShankElectrodesPerBlock;
            return LegacyGetQuadShankChannelNumber(shank, block, blockIndex);
        }

        static int LegacyGetQuadShankChannelNumber(int shank, int block, int blockIndex) => (shank, block) switch
        {
            (0, 0) => blockIndex + QuadShankElectrodesPerBlock * 0,
            (0, 1) => blockIndex + QuadShankElectrodesPerBlock * 2,
            (0, 2) => blockIndex + QuadShankElectrodesPerBlock * 4,
            (0, 3) => blockIndex + QuadShankElectrodesPerBlock * 6,
            (0, 4) => blockIndex + QuadShankElectrodesPerBlock * 5,
            (0, 5) => blockIndex + QuadShankElectrodesPerBlock * 7,
            (0, 6) => blockIndex + QuadShankElectrodesPerBlock * 1,
            (0, 7) => blockIndex + QuadShankElectrodesPerBlock * 3,
            (1, 0) => blockIndex + QuadShankElectrodesPerBlock * 1,
            (1, 1) => blockIndex + QuadShankElectrodesPerBlock * 3,
            (1, 2) => blockIndex + QuadShankElectrodesPerBlock * 5,
            (1, 3) => blockIndex + QuadShankElectrodesPerBlock * 7,
            (1, 4) => blockIndex + QuadShankElectrodesPerBlock * 4,
            (1, 5) => blockIndex + QuadShankElectrodesPerBlock * 6,
            (1, 6) => blockIndex + QuadShankElectrodesPerBlock * 0,
            (1, 7) => blockIndex + QuadShankElectrodesPerBlock * 2,
            (2, 0) => blockIndex + QuadShankElectrodesPerBlock * 4,
            (2, 1) => blockIndex + QuadShankElectrodesPerBlock * 6,
            (2, 2) => blockIndex + QuadShankElectrodesPerBlock * 0,
            (2, 3) => blockIndex + QuadShankElectrodesPerBlock * 2,
            (2, 4) => blockIndex + QuadShankElectrodesPerBlock * 1,
            (2, 5) => blockIndex + QuadShankElectrodesPerBlock * 3,
            (2, 6) => blockIndex + QuadShankElectrodesPerBlock * 5,
            (2, 7) => blockIndex + QuadShankElectrodesPerBlock * 7,
            (3, 0) => blockIndex + QuadShankElectrodesPerBlock * 5,
            (3, 1) => blockIndex + QuadShankElectrodesPerBlock * 7,
            (3, 2) => blockIndex + QuadShankElectrodesPerBlock * 1,
            (3, 3) => blockIndex + QuadShankElectrodesPerBlock * 3,
            (3, 4) => blockIndex + QuadShankElectrodesPerBlock * 0,
            (3, 5) => blockIndex + QuadShankElectrodesPerBlock * 2,
            (3, 6) => blockIndex + QuadShankElectrodesPerBlock * 4,
            (3, 7) => blockIndex + QuadShankElectrodesPerBlock * 6,
            _ => throw new ArgumentOutOfRangeException()
        };

        #endregion

        [Fact]
        public void ShankCount_DerivedFromContactData()
        {
            Assert.Equal(1, SingleShank().ShankCount);
            Assert.Equal(4, QuadShank().ShankCount);
        }

        [Fact]
        public void GetChannel_MatchesLegacySingleShankFormula_ForEveryContact()
        {
            var probe = SingleShank();
            for (int i = 0; i < probe.NumberOfContacts; i++)
                Assert.Equal(LegacySingleShankGetChannel(i), probe.GetChannel(i));
        }

        [Fact]
        public void GetChannel_MatchesLegacyQuadShankFormula_ForEveryContact()
        {
            var probe = QuadShank();
            for (int i = 0; i < probe.NumberOfContacts; i++)
                Assert.Equal(LegacyQuadShankGetChannel(i), probe.GetChannel(i));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void SelectBank_SingleShank_SelectsExpectedContactRange(int bankIndex)
        {
            var probe = SingleShank();
            probe.SelectBank(0, bankIndex);

            int start = bankIndex switch
            {
                0 => 0,
                1 => ChannelCount,
                2 => 2 * ChannelCount,
                3 => ElectrodesPerShank - ChannelCount,
                _ => throw new ArgumentOutOfRangeException(nameof(bankIndex))
            };
            var expectedContacts = new HashSet<int>(Enumerable.Range(start, ChannelCount));

            Assert.Equal(ChannelCount, probe.ChannelMap.Count);
            foreach (var kvp in probe.ChannelMap)
            {
                Assert.Contains(kvp.Value, expectedContacts);
                Assert.Equal(LegacySingleShankGetChannel(kvp.Value), kvp.Key);
            }
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 3)]
        public void SelectBank_QuadShank_SelectsExpectedContactRange(int shank, int bankIndex)
        {
            var probe = QuadShank();
            probe.SelectBank(shank, bankIndex);

            int start = bankIndex switch
            {
                0 => 0,
                1 => ChannelCount,
                2 => 2 * ChannelCount,
                3 => ElectrodesPerShank - ChannelCount,
                _ => throw new ArgumentOutOfRangeException(nameof(bankIndex))
            };
            var expectedContacts = Enumerable.Range(shank * ElectrodesPerShank + start, ChannelCount).ToHashSet();

            Assert.Equal(ChannelCount, probe.ChannelMap.Count);
            foreach (var kvp in probe.ChannelMap)
            {
                Assert.Contains(kvp.Value, expectedContacts);
                Assert.Equal(LegacyQuadShankGetChannel(kvp.Value), kvp.Key);
            }
        }

        [Fact]
        public void GetChannelPresets_SingleShank_HasFourBankPresetsPlusNone()
        {
            var presets = SingleShank().GetChannelPresets();
            Assert.Equal(5, presets.Count);
            Assert.Equal(NeuropixelsV2ChannelPreset.None, presets[0]);
        }

        [Fact]
        public void GetChannelPresets_QuadShank_HasTwentyNinePresetsPlusNone()
        {
            var presets = QuadShank().GetChannelPresets();
            Assert.Equal(30, presets.Count);
            Assert.Equal(NeuropixelsV2ChannelPreset.None, presets[0]);
        }

        [Fact]
        public void BankCount_IsFour()
        {
            Assert.Equal(4, SingleShank().BankCount);
            Assert.Equal(4, QuadShank().BankCount);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GetChannelPresets_BankEntriesMatchSelectBank_SingleShank(int bankIndex)
        {
            var viaSelectBank = SingleShank();
            viaSelectBank.SelectBank(0, bankIndex);

            var viaPreset = SingleShank();
            viaPreset.SelectPreset(viaPreset.GetChannelPresets()[bankIndex + 1]); // index 0 is None

            Assert.Equal(
                new SortedSet<int>(viaSelectBank.ChannelMap.Values),
                new SortedSet<int>(viaPreset.ChannelMap.Values));
        }

        [Fact]
        public void SelectBank_ThrowsOutOfRangeForInvalidBankIndex()
        {
            var probe = SingleShank();
            Assert.Throws<ArgumentOutOfRangeException>(() => probe.SelectBank(0, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => probe.SelectBank(0, -1));
        }

        [Theory]
        [InlineData("NP2003")]
        [InlineData("np2003")]
        public void VariantRegistry_ResolvesSingleShankPartNumber(string partNumber)
        {
            var variant = NeuropixelsV2VariantRegistry.Resolve(partNumber);
            Assert.Equal(1, variant.ShankCount);
        }

        // These use the earlier "Phase 1" ASIC with a 14-bit ADC, which does not change the channel mapping
        // (see NeuropixelsV2Variants.cs).
        [Theory]
        [InlineData("NP2000")]
        [InlineData("NP2004")]
        [InlineData("PRB2_1_2_0640_0")]
        public void VariantRegistry_ConfirmedSingleShankAliases_ShareDescriptorWithNP2003(string partNumber)
        {
            var canonical = NeuropixelsV2VariantRegistry.Resolve("NP2003");
            var resolved = NeuropixelsV2VariantRegistry.Resolve(partNumber);

            Assert.Same(canonical, resolved);
            Assert.Equal(1, resolved.ShankCount);
        }

        // NB: These part numbers are mapped to NP2003 only because they have the same electrode and shank
        // counts. The mapping has not been checked against any source.
        [Theory]
        [InlineData("NP2005")]
        [InlineData("NP2006")]
        public void VariantRegistry_BestGuessSingleShankSiblings_ShareDescriptorWithNP2003(string partNumber)
        {
            var canonical = NeuropixelsV2VariantRegistry.Resolve("NP2003");
            var resolved = NeuropixelsV2VariantRegistry.Resolve(partNumber);

            Assert.Same(canonical, resolved);
            Assert.Equal(1, resolved.ShankCount);
        }

        [Theory]
        [InlineData("NP2013")]
        [InlineData("np2013")]
        public void VariantRegistry_ResolvesQuadShankPartNumber(string partNumber)
        {
            var variant = NeuropixelsV2VariantRegistry.Resolve(partNumber);
            Assert.Equal(4, variant.ShankCount);
        }

        // NP2010 and PRB2_4_2_0640_0 use the "Phase 1" ASIC, as above. NP2014 is NP2013 with a metal cap.
        [Theory]
        [InlineData("NP2010")]
        [InlineData("NP2014")]
        [InlineData("PRB2_4_2_0640_0")]
        public void VariantRegistry_ConfirmedQuadShankAliases_ShareDescriptorWithNP2013(string partNumber)
        {
            var canonical = NeuropixelsV2VariantRegistry.Resolve("NP2013");
            var resolved = NeuropixelsV2VariantRegistry.Resolve(partNumber);

            Assert.Same(canonical, resolved);
            Assert.Equal(4, resolved.ShankCount);
        }

        [Fact]
        public void VariantRegistry_Resolve_ThrowsNotSupportedForUnknownPartNumber()
        {
            Assert.Throws<NotSupportedException>(() => NeuropixelsV2VariantRegistry.Resolve("NOT_A_REAL_PART_NUMBER"));
        }

        [Fact]
        public void ValidateProbePartNumber_ThrowsWhenEepromReadEmpty()
        {
            Assert.Throws<ArgumentException>(() => NeuropixelsV2Helper.ValidateProbePartNumber(null, QuadShank()));
            Assert.Throws<ArgumentException>(() => NeuropixelsV2Helper.ValidateProbePartNumber("", QuadShank()));
        }

        [Fact]
        public void ValidateProbePartNumber_PassesWhenPartNumberMatchesModelName()
        {
            var probe = QuadShank();
            NeuropixelsV2Helper.ValidateProbePartNumber(probe.Probe.Annotations.ModelName, probe);
        }

        [Fact]
        public void ValidateProbePartNumber_ThrowsOnMismatch()
        {
            var probe = QuadShank();
            Assert.Throws<ArgumentException>(() => NeuropixelsV2Helper.ValidateProbePartNumber("NOT_A_REAL_PART_NUMBER", probe));
        }

        static int CountSetBits(BitArray bits)
        {
            int count = 0;
            foreach (bool b in bits) if (b) count++;
            return count;
        }

        [Fact]
        public void CreateShankBits_Tip_SetsBitsOnlyOnEverySelectedShank()
        {
            var config = new NeuropixelsV2ProbeConfiguration
            {
                Reference = NeuropixelsV2ReferenceSource.Tip,
                TipReferenceShanks = new List<int> { 0, 2 },
            };

            var shankBits = config.CreateShankBits(4);

            Assert.Equal(4, shankBits.Length);
            Assert.True(CountSetBits(shankBits[0]) > 0);
            Assert.Equal(0, CountSetBits(shankBits[1]));
            Assert.True(CountSetBits(shankBits[2]) > 0);
            Assert.Equal(0, CountSetBits(shankBits[3]));
        }

        [Fact]
        public void CreateShankBits_Tip_ThrowsWhenNoShanksSelected()
        {
            var config = new NeuropixelsV2ProbeConfiguration { Reference = NeuropixelsV2ReferenceSource.Tip };
            Assert.Throws<InvalidOperationException>(() => config.CreateShankBits(4));
        }

        [Fact]
        public void CreateShankBits_Tip_ThrowsWhenSelectedShankOutOfRange()
        {
            var config = new NeuropixelsV2ProbeConfiguration
            {
                Reference = NeuropixelsV2ReferenceSource.Tip,
                TipReferenceShanks = new List<int> { 5 },
            };
            Assert.Throws<InvalidOperationException>(() => config.CreateShankBits(4));
        }

        [Fact]
        public void CreateShankBits_External_SetsBitsOnEveryShankRegardlessOfTipReferenceShanks()
        {
            var config = new NeuropixelsV2ProbeConfiguration { Reference = NeuropixelsV2ReferenceSource.External };
            var shankBits = config.CreateShankBits(4);
            Assert.All(shankBits, bits => Assert.True(CountSetBits(bits) > 0));
        }

        [Fact]
        public void CreateShankBits_Ground_SetsNoBits()
        {
            var config = new NeuropixelsV2ProbeConfiguration { Reference = NeuropixelsV2ReferenceSource.Ground };
            var shankBits = config.CreateShankBits(4);
            Assert.All(shankBits, bits => Assert.Equal(0, CountSetBits(bits)));
        }

        [Theory]
        [MemberData(nameof(ReferenceConfigurations))]
        public void NeuropixelsV2ProbeConfiguration_RoundTripsThroughXmlSerializer(NeuropixelsV2ReferenceSource reference, int[] tipShanks)
        {
            var original = new NeuropixelsV2ProbeConfiguration
            {
                Reference = reference,
                TipReferenceShanks = new List<int>(tipShanks),
                InvertPolarity = false,
                GainCalibrationFileName = "cal.csv",
                ProbeInterfaceFileName = "probe.json",
            };

            var serializer = new System.Xml.Serialization.XmlSerializer(typeof(NeuropixelsV2ProbeConfiguration));
            using var stream = new MemoryStream();
            serializer.Serialize(stream, original);
            stream.Position = 0;
            var roundTripped = (NeuropixelsV2ProbeConfiguration)serializer.Deserialize(stream);

            Assert.Equal(original.Reference, roundTripped.Reference);
            Assert.Equal(original.TipReferenceShanks, roundTripped.TipReferenceShanks);
            Assert.Equal(original.InvertPolarity, roundTripped.InvertPolarity);
            Assert.Equal(original.GainCalibrationFileName, roundTripped.GainCalibrationFileName);
            Assert.Equal(original.ProbeInterfaceFileName, roundTripped.ProbeInterfaceFileName);
        }

        public static IEnumerable<object[]> ReferenceConfigurations()
        {
            yield return new object[] { NeuropixelsV2ReferenceSource.External, Array.Empty<int>() };
            yield return new object[] { NeuropixelsV2ReferenceSource.Ground, Array.Empty<int>() };
            yield return new object[] { NeuropixelsV2ReferenceSource.Tip, new[] { 0 } };
            yield return new object[] { NeuropixelsV2ReferenceSource.Tip, new[] { 0, 2, 3 } };
        }
    }
}
