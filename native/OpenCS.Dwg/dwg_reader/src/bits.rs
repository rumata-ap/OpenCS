//! ODA Open Design Specification 5.4.1, §§2.2–2.10, 2.13, pp.7–15.
//! Own bounded cursor and scalar implementation from the data descriptions.
//! Verified by scalar vectors, unaligned reads, defaults, handles and EOF tests.

use crate::error::{Error, ErrorKind, Result};

#[derive(Clone, Debug)]
pub struct BitReader<'a> {
    bytes: &'a [u8],
    position: usize,
    end: usize,
    origin: usize,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct HandleRef {
    pub code: u8,
    pub value: u64,
}

impl HandleRef {
    pub fn resolve(self, reference: u64) -> Result<u64> {
        let value = match self.code {
            0 | 2 | 3 | 4 | 5 => Some(self.value),
            6 if self.value == 0 => reference.checked_add(1),
            8 if self.value == 0 => reference.checked_sub(1),
            10 => reference.checked_add(self.value),
            12 => reference.checked_sub(self.value),
            _ => None,
        };
        value.ok_or_else(|| Error::new(ErrorKind::InvalidEncoding, 0, "handle reference"))
    }
}

impl<'a> BitReader<'a> {
    pub fn new(bytes: &'a [u8]) -> Result<Self> {
        Self::with_origin(bytes, 0)
    }

    pub(crate) fn with_origin(bytes: &'a [u8], origin: usize) -> Result<Self> {
        let end = bytes
            .len()
            .checked_mul(8)
            .ok_or_else(|| Error::new(ErrorKind::LimitExceeded, origin, "bit length"))?;
        Ok(Self {
            bytes,
            position: 0,
            end,
            origin,
        })
    }

    pub fn position(&self) -> usize {
        self.position
    }
    pub fn remaining(&self) -> usize {
        self.end - self.position
    }
    pub(crate) fn offset(&self) -> usize {
        self.origin + self.position / 8
    }

    pub(crate) fn restrict(&mut self, end: usize) -> Result<()> {
        if end < self.position || end > self.end {
            return Err(self.error(ErrorKind::InvalidStructure, "object data end"));
        }
        self.end = end;
        Ok(())
    }

    pub(crate) fn seek(&mut self, position: usize) -> Result<()> {
        if position > self.end {
            return Err(self.error(ErrorKind::UnexpectedEof, "bit position"));
        }
        self.position = position;
        Ok(())
    }

    pub(crate) fn error(&self, kind: ErrorKind, context: &'static str) -> Error {
        Error::new(kind, self.offset(), context)
    }

    pub fn skip(&mut self, bits: usize) -> Result<()> {
        if bits > self.remaining() {
            return Err(self.error(ErrorKind::UnexpectedEof, "skip bits"));
        }
        self.position += bits;
        Ok(())
    }

    pub fn skip_bytes(&mut self, bytes: usize) -> Result<()> {
        let bits = bytes
            .checked_mul(8)
            .ok_or_else(|| self.error(ErrorKind::LimitExceeded, "byte-to-bit length"))?;
        self.skip(bits)
    }

    pub fn bits(&mut self, count: u8) -> Result<u64> {
        if count > 64 {
            return Err(self.error(ErrorKind::InvalidEncoding, "bit width"));
        }
        if usize::from(count) > self.remaining() {
            return Err(self.error(ErrorKind::UnexpectedEof, "read bits"));
        }
        let mut value = 0;
        for _ in 0..count {
            let bit = (self.bytes[self.position / 8] >> (7 - self.position % 8)) & 1;
            value = (value << 1) | u64::from(bit);
            self.position += 1;
        }
        Ok(value)
    }

    pub fn bit(&mut self) -> Result<bool> {
        Ok(self.bits(1)? != 0)
    }
    pub fn byte(&mut self) -> Result<u8> {
        Ok(self.bits(8)? as u8)
    }
    pub fn u16_le(&mut self) -> Result<u16> {
        Ok(u16::from_le_bytes([self.byte()?, self.byte()?]))
    }
    pub fn u32_le(&mut self) -> Result<u32> {
        let mut bytes = [0; 4];
        for byte in &mut bytes {
            *byte = self.byte()?;
        }
        Ok(u32::from_le_bytes(bytes))
    }
    pub fn raw_double(&mut self) -> Result<f64> {
        let mut bytes = [0; 8];
        for byte in &mut bytes {
            *byte = self.byte()?;
        }
        let value = f64::from_le_bytes(bytes);
        if !value.is_finite() {
            return Err(self.error(ErrorKind::InvalidEncoding, "nonfinite double"));
        }
        Ok(value)
    }
    pub fn bit_short(&mut self) -> Result<u16> {
        match self.bits(2)? {
            0 => self.u16_le(),
            1 => Ok(u16::from(self.byte()?)),
            2 => Ok(0),
            _ => Ok(256),
        }
    }
    pub fn bit_long(&mut self) -> Result<u32> {
        match self.bits(2)? {
            0 => self.u32_le(),
            1 => Ok(u32::from(self.byte()?)),
            2 => Ok(0),
            _ => Err(self.error(ErrorKind::InvalidEncoding, "reserved BL opcode")),
        }
    }
    pub fn bit_double(&mut self) -> Result<f64> {
        match self.bits(2)? {
            0 => self.raw_double(),
            1 => Ok(1.0),
            2 => Ok(0.0),
            _ => Err(self.error(ErrorKind::InvalidEncoding, "reserved BD opcode")),
        }
    }
    pub fn default_double(&mut self, default: f64) -> Result<f64> {
        if !default.is_finite() {
            return Err(self.error(ErrorKind::InvalidEncoding, "nonfinite default"));
        }
        let mode = self.bits(2)?;
        if mode == 3 {
            return self.raw_double();
        }
        let mut bytes = default.to_le_bytes();
        if mode == 2 {
            bytes[4] = self.byte()?;
            bytes[5] = self.byte()?;
        }
        if mode != 0 {
            for byte in &mut bytes[..4] {
                *byte = self.byte()?;
            }
        }
        let value = f64::from_le_bytes(bytes);
        if !value.is_finite() {
            return Err(self.error(ErrorKind::InvalidEncoding, "nonfinite DD"));
        }
        Ok(value)
    }
    pub fn thickness(&mut self) -> Result<f64> {
        if self.bit()? {
            Ok(0.0)
        } else {
            self.bit_double()
        }
    }
    pub fn extrusion(&mut self) -> Result<[f64; 3]> {
        if self.bit()? {
            Ok([0.0, 0.0, 1.0])
        } else {
            Ok([self.bit_double()?, self.bit_double()?, self.bit_double()?])
        }
    }
    pub fn modular_unsigned(&mut self) -> Result<u64> {
        self.modular(false).map(|(n, _)| n)
    }
    pub fn modular_signed(&mut self) -> Result<i64> {
        let (value, negative) = self.modular(true)?;
        let value =
            i64::try_from(value).map_err(|_| self.error(ErrorKind::InvalidEncoding, "MC range"))?;
        Ok(if negative { -value } else { value })
    }
    fn modular(&mut self, signed: bool) -> Result<(u64, bool)> {
        let mut value = 0u64;
        for group in 0..10 {
            let byte = self.byte()?;
            let last = byte & 0x80 == 0;
            let negative = signed && last && byte & 0x40 != 0;
            let payload = u64::from(byte & if signed && last { 0x3f } else { 0x7f });
            let shift = group * 7;
            if group == 9 && payload > 1 {
                return Err(self.error(ErrorKind::InvalidEncoding, "MC overflow"));
            }
            value |= payload << shift;
            if last {
                return Ok((value, negative));
            }
        }
        Err(self.error(ErrorKind::InvalidEncoding, "unterminated MC"))
    }
    pub fn modular_short(&mut self) -> Result<u32> {
        let first = self.u16_le()?;
        if first & 0x8000 == 0 {
            return Ok(u32::from(first));
        }
        let second = self.u16_le()?;
        if second & 0x8000 != 0 {
            return Err(self.error(ErrorKind::InvalidEncoding, "MS exceeds two words"));
        }
        Ok(u32::from(first & 0x7fff) | (u32::from(second) << 15))
    }
    pub fn handle(&mut self) -> Result<HandleRef> {
        let prefix = self.byte()?;
        let length = prefix & 15;
        if length > 8 {
            return Err(self.error(ErrorKind::InvalidEncoding, "handle length"));
        }
        let mut value = 0;
        for _ in 0..length {
            value = (value << 8) | u64::from(self.byte()?);
        }
        Ok(HandleRef {
            code: prefix >> 4,
            value,
        })
    }
}
