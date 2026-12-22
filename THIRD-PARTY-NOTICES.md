# Сторонние компоненты OpenCS

OpenCS распространяется под GNU GPL v3 (файл `LICENSE`). В поставку входят сторонние компоненты, перечисленные ниже, со своими лицензиями; все они допускают распространение вместе с программой под GPL v3. Этот файл копируется в поставку рядом с `OpenCS.exe`.

Перечень охватывает нативные решатели и вложенные в репозиторий библиотеки; пакеты NuGet, подключаемые при сборке, сопровождаются лицензиями в своих пакетах.

## Векторные PDF

- [PdfPig 0.1.16](https://www.nuget.org/packages/PdfPig/0.1.16) и [PdfPig.Rendering.Skia 0.1.16.8](https://www.nuget.org/packages/PdfPig.Rendering.Skia/0.1.16.8) используются без изменения. Лицензия Apache 2.0 приведена ниже.
- SkiaSharp 3.119.4 и HarfBuzzSharp 8.3.1.5. Copyright (c) 2015-2016 Xamarin, Inc. Copyright (c) 2017-2018 Microsoft Corporation. Текст MIT License приведён ниже.

## HiGHS — решатель линейного программирования

- Где: `runtimes\<rid>\native\highs.dll` (пакет NuGet `Highs.Native` 1.16.1), проект `CSlimit`.
- Сайт: https://highs.dev, исходники: https://github.com/ERGO-Code/HiGHS
- Лицензия: MIT, «Copyright (c) 2026 HiGHS». Текст — раздел «MIT License» ниже.

## Clarabel — решатель конической и линейной оптимизации

- Где: `runtimes\win-x64\native\clarabel_ffi.dll`, проект `CSlimit`. Обёртка `clarabel_ffi` — часть OpenCS (исходник `CSlimit/native/clarabel_ffi`, GPL v3); в неё статически собраны крейт `clarabel` 0.11.1 и его зависимости (таблица ниже).
- Исходники: https://github.com/oxfordcontrol/Clarabel.rs
- Лицензия: Apache 2.0, «Copyright 2022 University of Oxford Control Group». Файла NOTICE в крейте нет. Текст — раздел «Apache License 2.0» ниже.

### Зависимости clarabel_ffi (по `Cargo.lock`, цель x86_64-pc-windows-gnu)

Для крейтов с выбором лицензии («A OR B») OpenCS пользуется MIT или Apache 2.0. Крейты с пометкой «только при сборке» — процедурные макросы: в DLL их код не попадает. Все лицензии совместимы с GPL v3.

| Крейт | Версия | Лицензия | Авторы | Примечание |
|---|---|---|---|---|
| amd | 0.2.2 | BSD-3-Clause | — |  |
| bitflags | 2.13.2 | MIT OR Apache-2.0 | The Rust Project Developers |  |
| bytemuck | 1.25.2 | Zlib OR Apache-2.0 OR MIT | Lokathor |  |
| byteorder | 1.5.1 | Unlicense OR MIT | Andrew Gallant |  |
| cfg-if | 1.0.5 | MIT OR Apache-2.0 | Alex Crichton |  |
| clarabel | 0.11.1 | Apache-2.0 | Paul Goulart |  |
| crossbeam-deque | 0.8.8 | MIT OR Apache-2.0 | — |  |
| crossbeam-epoch | 0.9.21 | MIT OR Apache-2.0 | — |  |
| crossbeam-utils | 0.8.23 | MIT OR Apache-2.0 | — |  |
| darling | 0.14.4 | MIT | Ted Driggs |  |
| darling_core | 0.14.4 | MIT | Ted Driggs |  |
| darling_macro | 0.14.4 | MIT | Ted Driggs | только при сборке |
| derive_builder | 0.11.2 | MIT/Apache-2.0 | Colin Kiegel, Pascal Hertleif, Jan-Erik Rediger, Ted Driggs |  |
| derive_builder_core | 0.11.2 | MIT/Apache-2.0 | Colin Kiegel, Pascal Hertleif, Jan-Erik Rediger, Ted Driggs |  |
| derive_builder_macro | 0.11.2 | MIT/Apache-2.0 | Colin Kiegel, Pascal Hertleif, Jan-Erik Rediger, Ted Driggs | только при сборке |
| dyn-stack | 0.13.2 | MIT | sarah |  |
| dyn-stack-macros | 0.1.3 | MIT | sarah quiñones<sarah@veganb.tw> | только при сборке |
| either | 1.19.0 | MIT OR Apache-2.0 | — |  |
| enum_dispatch | 0.3.13 | MIT OR Apache-2.0 | Anton Lazarev | только при сборке |
| equator | 0.2.2 | MIT | sarah |  |
| equator | 0.4.2 | MIT | sarah |  |
| equator-macro | 0.2.1 | MIT | sarah | только при сборке |
| equator-macro | 0.4.2 | MIT | sarah | только при сборке |
| faer | 0.21.9 | MIT | sarah quiñones |  |
| faer-macros | 0.21.0 | MIT | sarah quiñones | только при сборке |
| faer-traits | 0.21.5 | MIT | sarah quiñones |  |
| fnv | 1.0.7 | Apache-2.0 / MIT | Alex Crichton |  |
| gemm | 0.18.2 | MIT | sarah |  |
| gemm-c32 | 0.18.2 | MIT | sarah |  |
| gemm-c64 | 0.18.2 | MIT | sarah |  |
| gemm-common | 0.18.2 | MIT | sarah |  |
| gemm-f32 | 0.18.2 | MIT | sarah |  |
| gemm-f64 | 0.18.2 | MIT | sarah |  |
| generativity | 1.2.1 | MIT OR Apache-2.0 | — |  |
| getrandom | 0.2.17 | MIT OR Apache-2.0 | The Rand Project Developers |  |
| ident_case | 1.0.1 | MIT/Apache-2.0 | Ted Driggs |  |
| itertools | 0.11.0 | MIT OR Apache-2.0 | bluss |  |
| itoa | 1.0.19 | MIT OR Apache-2.0 | David Tolnay |  |
| lazy_static | 1.5.1 | MIT OR Apache-2.0 | Marvin Löbel |  |
| libm | 0.2.16 | MIT | Alex Crichton, Amanieu d'Antras, Jorge Aparicio, Trevor Gross |  |
| memchr | 2.8.4 | Unlicense OR MIT | Andrew Gallant, bluss |  |
| nano-gemm | 0.1.3 | MIT | — |  |
| nano-gemm-c32 | 0.1.0 | MIT | sarah |  |
| nano-gemm-c64 | 0.1.0 | MIT | sarah |  |
| nano-gemm-core | 0.1.0 | MIT | sarah |  |
| nano-gemm-f32 | 0.1.0 | MIT | sarah |  |
| nano-gemm-f64 | 0.1.0 | MIT | sarah |  |
| npyz | 0.8.4 | MIT | Michael Lamparski, Pavel Potocek |  |
| num-bigint | 0.4.8 | MIT OR Apache-2.0 | The Rust Project Developers |  |
| num-complex | 0.4.6 | MIT OR Apache-2.0 | The Rust Project Developers |  |
| num-integer | 0.1.47 | MIT OR Apache-2.0 | The Rust Project Developers |  |
| num-traits | 0.2.19 | MIT OR Apache-2.0 | The Rust Project Developers |  |
| once_cell | 1.21.4 | MIT OR Apache-2.0 | Aleksey Kladov |  |
| paste | 1.0.15 | MIT OR Apache-2.0 | David Tolnay | только при сборке |
| pest | 2.9.7 | MIT OR Apache-2.0 | Dragoș Tiselice |  |
| pest_derive | 2.9.7 | MIT OR Apache-2.0 | Dragoș Tiselice | только при сборке |
| pest_generator | 2.9.7 | MIT OR Apache-2.0 | Dragoș Tiselice |  |
| pest_meta | 2.9.7 | MIT OR Apache-2.0 | Dragoș Tiselice |  |
| pest_stack_guard | 1.0.1 | MIT OR Apache-2.0 | Tomas Tauber |  |
| ppv-lite86 | 0.2.21 | MIT OR Apache-2.0 | The CryptoCorrosion Contributors |  |
| proc-macro2 | 1.0.107 | MIT OR Apache-2.0 | David Tolnay, Alex Crichton |  |
| pulp | 0.21.5 | MIT | sarah |  |
| py_literal | 0.4.0 | MIT OR Apache-2.0 | Jim Turner |  |
| quote | 1.0.47 | MIT OR Apache-2.0 | David Tolnay |  |
| rand | 0.8.8 | MIT OR Apache-2.0 | The Rand Project Developers, The Rust Project Developers |  |
| rand_chacha | 0.3.1 | MIT OR Apache-2.0 | The Rand Project Developers, The Rust Project Developers, The CryptoCorrosion Contributors |  |
| rand_core | 0.6.4 | MIT OR Apache-2.0 | The Rand Project Developers, The Rust Project Developers |  |
| rand_distr | 0.4.3 | MIT OR Apache-2.0 | The Rand Project Developers |  |
| raw-cpuid | 11.6.0 | MIT | Gerd Zellweger |  |
| rayon | 1.12.0 | MIT OR Apache-2.0 | — |  |
| rayon-core | 1.13.0 | MIT OR Apache-2.0 | — |  |
| reborrow | 0.5.5 | MIT | sarah |  |
| seq-macro | 0.3.6 | MIT OR Apache-2.0 | David Tolnay | только при сборке |
| serde | 1.0.229 | MIT OR Apache-2.0 | Erick Tryzelaar, David Tolnay |  |
| serde-big-array | 0.5.1 | MIT OR Apache-2.0 | est31, David Tolnay |  |
| serde_core | 1.0.229 | MIT OR Apache-2.0 | Erick Tryzelaar, David Tolnay |  |
| serde_derive | 1.0.229 | MIT OR Apache-2.0 | Erick Tryzelaar, David Tolnay | только при сборке |
| serde_json | 1.0.157 | MIT OR Apache-2.0 | — |  |
| strsim | 0.10.0 | MIT | Danny Guo |  |
| syn | 1.0.109 | MIT OR Apache-2.0 | David Tolnay |  |
| syn | 2.0.119 | MIT OR Apache-2.0 | David Tolnay |  |
| syn | 3.0.10 | MIT OR Apache-2.0 | David Tolnay |  |
| thiserror | 1.0.69 | MIT OR Apache-2.0 | David Tolnay |  |
| thiserror-impl | 1.0.69 | MIT OR Apache-2.0 | David Tolnay | только при сборке |
| ucd-trie | 0.1.8 | MIT OR Apache-2.0 | Andrew Gallant |  |
| unicode-ident | 1.0.27 | (MIT OR Apache-2.0) AND Unicode-3.0 | David Tolnay |  |
| zerocopy | 0.8.66 | BSD-2-Clause OR Apache-2.0 OR MIT | — |  |
| zmij | 1.0.23 | MIT | David Tolnay |  |

## Triangle.NET — триангуляция

- Где: `Triangle.dll` (сборка 1.0.0.0, 2012; в репозитории — `CSTriangulation/libs/Triangle/Triangle.dll`), проекты `CSTriangulation`, `CSlimit`.
- Исходники: https://github.com/wo80/Triangle.NET (порт на C# программы Triangle Дж. Р. Шевчука).
- Лицензия: MIT — используется выпуск 1.0 (2012), опубликованный под MIT на CodePlex (triangle.codeplex.com). Более поздние версии из репозитория wo80/Triangle.NET не используются.

## Тексты лицензий

### MIT License

Copyright (c) <год> <правообладатели> — см. строки «Copyright» и авторов выше.

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

### BSD 3-Clause License (крейт amd)

```
AMD, Copyright (c), 1996-2015, Timothy A. Davis,
Patrick R. Amestoy, and Iain S. Duff.
Copyright (c) 2011-2022 Richard W. Lincoln.
All Rights Reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:
    * Redistributions of source code must retain the above copyright
      notice, this list of conditions and the following disclaimer.
    * Redistributions in binary form must reproduce the above copyright
      notice, this list of conditions and the following disclaimer in the
      documentation and/or other materials provided with the distribution.
    * Neither the name of the organizations to which the authors are
      affiliated, nor the names of its contributors may be used to endorse
      or promote products derived from this software without specific prior
      written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDERS BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH
DAMAGE.
```

### Apache License 2.0

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   Copyright 2022 University of Oxford Control Group

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```
