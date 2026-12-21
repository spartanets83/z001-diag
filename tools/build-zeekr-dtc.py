#!/usr/bin/env python3
"""Builds data/dtc/zeekr.yaml: DTC meanings for the Zeekr 001 that passed the >90 % confidence bar (stage 7, trip 3;
wording checked against the Zeekr 001 2021-2023 table, see tools/build-zeekr-2023-dtc.py).

SAE codes: the title of each code was checked in obdex (reviewed 2026-10..11, at least two code lists and
two sources, most with manufacturer documents) and the module that set it on the car must fit the code.
Manufacturer codes: only families confirmed by public manufacturer documents and by the car's own data.
Russian texts are written by hand, not machine translated."""
import json, sys

SAE = {
 # code: (en, ru)
 "B00D5": ("Restraint system passenger disable indicator", "Индикатор отключения подушки пассажира"),
 "C0020": ("ABS pump motor circuit", "Цепь электродвигателя насоса ABS"),
 "C0031": ("Left front wheel speed sensor", "Датчик скорости левого переднего колеса"),
 "C0034": ("Right front wheel speed sensor", "Датчик скорости правого переднего колеса"),
 "C0037": ("Left rear wheel speed sensor", "Датчик скорости левого заднего колеса"),
 "C003A": ("Right rear wheel speed sensor", "Датчик скорости правого заднего колеса"),
 "C0049": ("Brake fluid level", "Уровень тормозной жидкости"),
 "C0051": ("Steering wheel position sensor", "Датчик положения рулевого колеса"),
 "C0061": ("Lateral acceleration sensor", "Датчик поперечного ускорения"),
 "C0062": ("Longitudinal acceleration sensor", "Датчик продольного ускорения"),
 "C0063": ("Yaw rate sensor", "Датчик скорости рысканья"),
 "C006B": ("Stability system active too long", "Система стабилизации работает слишком долго"),
 "C0072": ("Brake temperature too high", "Перегрев тормозов"),
 "C0074": ("Requested driving torque", "Запрошенный тяговый момент"),
 "C0501": ("Left front wheel speed sensor A range/performance", "Датчик скорости левого переднего колеса A: выход за диапазон или нарушение работы"),
 "C0503": ("Left front wheel speed sensor A circuit high", "Датчик скорости левого переднего колеса A: высокий уровень в цепи"),
 "C0505": ("Left front wheel speed sensor A correlation", "Датчик скорости левого переднего колеса A: расхождение с другими колёсами"),
 "C0507": ("Right front wheel speed sensor A range/performance", "Датчик скорости правого переднего колеса A: выход за диапазон или нарушение работы"),
 "C0509": ("Right front wheel speed sensor A circuit high", "Датчик скорости правого переднего колеса A: высокий уровень в цепи"),
 "C050B": ("Right front wheel speed sensor A correlation", "Датчик скорости правого переднего колеса A: расхождение с другими колёсами"),
 "C050D": ("Left rear wheel speed sensor A range/performance", "Датчик скорости левого заднего колеса A: выход за диапазон или нарушение работы"),
 "C050F": ("Left rear wheel speed sensor A circuit high", "Датчик скорости левого заднего колеса A: высокий уровень в цепи"),
 "C0511": ("Left rear wheel speed sensor A correlation", "Датчик скорости левого заднего колеса A: расхождение с другими колёсами"),
 "C0513": ("Right rear wheel speed sensor A range/performance", "Датчик скорости правого заднего колеса A: выход за диапазон или нарушение работы"),
 "C0515": ("Right rear wheel speed sensor A circuit high", "Датчик скорости правого заднего колеса A: высокий уровень в цепи"),
 "C0517": ("Right rear wheel speed sensor A correlation", "Датчик скорости правого заднего колеса A: расхождение с другими колёсами"),
 "C0518": ("Left front wheel speed sensor, mechanical", "Датчик скорости левого переднего колеса: механическая неисправность (зубчатый венец, зазор)"),
 "C0519": ("Right front wheel speed sensor, mechanical", "Датчик скорости правого переднего колеса: механическая неисправность (зубчатый венец, зазор)"),
 "C051A": ("Left rear wheel speed sensor, mechanical", "Датчик скорости левого заднего колеса: механическая неисправность (зубчатый венец, зазор)"),
 "C051B": ("Right rear wheel speed sensor, mechanical", "Датчик скорости правого заднего колеса: механическая неисправность (зубчатый венец, зазор)"),
 "C053B": ("ABS valves supply voltage circuit/open", "Питание клапанов ABS: неисправность цепи или обрыв"),
 "C053C": ("Wheel speed sensor generic range/performance", "Датчики скорости колёс: общий выход за диапазон или нарушение работы"),
 "C053D": ("Brake pressure sensor A range/performance", "Датчик давления в тормозной системе A: выход за диапазон или нарушение работы"),
 "C0546": ("VIN not programmed or incompatible", "VIN не записан или не совпадает"),
 "C055E": ("Brake hydraulic circuit A leak", "Утечка в тормозном гидроконтуре A"),
 "C055F": ("Brake hydraulic unit performance", "Гидроблок тормозной системы: нарушение работы"),
 "C0564": ("ABS control module system voltage low", "Блок ABS: низкое напряжение питания"),
 "C0595": ("Brake booster internal power driver range/performance", "Электроусилитель тормозов, внутренний силовой драйвер: нарушение работы"),
 "C0599": ("Brake booster control module missing calibration", "Блок электроусилителя тормозов: нет калибровки"),
 "P0562": ("System voltage low", "Низкое напряжение бортовой сети"),
 "P05FF": ("Brake pressure sensor / brake pedal position sensor correlation", "Расхождение датчика давления тормозов и датчика положения педали"),
 "P0601": ("Internal control module memory checksum error", "Ошибка контрольной суммы памяти блока"),
 "P0604": ("Internal control module RAM error", "Ошибка оперативной памяти блока"),
 "P062C": ("Internal control module vehicle speed performance", "Блок: нарушение расчёта скорости автомобиля"),
 "P084F": ("Park/neutral switch output circuit", "Выходная цепь сигнала «P/N» селектора"),
 "P085A": ("Gear shift control module B communication circuit", "Цепь связи с блоком селектора передач B"),
 "P0A0A": ("High voltage system interlock circuit A", "Цепь A блокировки высоковольтной системы (HVIL)"),
 "P0A90": ("Drive motor A performance", "Тяговый электромотор A: нарушение работы"),
 "P0A91": ("Drive motor B performance", "Тяговый электромотор B: нарушение работы"),
 "P0AA8": ("EV battery voltage isolation sensor circuit range/performance", "Датчик контроля изоляции высоковольтной батареи: выход за диапазон или нарушение работы"),
 "P0C19": ("Drive motor A torque delivered performance", "Тяговый электромотор A: фактический момент не соответствует"),
 "P0C1A": ("Drive motor B torque delivered performance", "Тяговый электромотор B: фактический момент не соответствует"),
 "P0CC2": ("Drive motor A coolant pump control circuit range/performance", "Насос охлаждения тягового мотора A, цепь управления: нарушение работы"),
 "P0D27": ("Battery charger input voltage too low", "Бортовое зарядное устройство: слишком низкое входное напряжение"),
 "P0D83": ("Battery charger input circuit high", "Бортовое зарядное устройство: высокий уровень во входной цепи"),
 "P0D9E": ("Battery charger A coupler lock position sensor circuit", "Цепь датчика положения замка зарядного разъёма"),
 "P267F": ("Control module internal temperature sensor A circuit intermittent/erratic", "Внутренний датчик температуры блока A: нестабильный сигнал"),
 "U0028": ("Vehicle communication bus A (Chassis CAN)", "Шина связи автомобиля A (шасси-шина CAN)"),
 "U0037": ("Vehicle communication bus B (Body CAN)", "Шина связи автомобиля B (кузовная шина CAN)"),
 "U0055": ("Vehicle communication bus D", "Шина связи автомобиля D"),
 "U0064": ("Vehicle communication bus E (Propulsion CAN)", "Шина связи автомобиля E (шина CAN силовой установки)"),
 "U0074": ("Control module communication bus B off", "Шина связи блоков B отключена"),
 "U0080": ("Vehicle communication bus F", "Шина связи автомобиля F"),
 "U0100": ("Lost communication with engine control module (ECM)", "Нет связи с блоком управления силовой установкой (ECM)"),
 "U0103": ("Lost communication with gear shift control module A", "Нет связи с блоком селектора передач A"),
 "U0110": ("Lost communication with drive motor control module A", "Нет связи с блоком управления тяговым мотором A"),
 "U0121": ("Lost communication with brake control module (BCM)", "Нет связи с блоком управления тормозами (BCM, ABS)"),
 "U0128": ("Lost communication with park brake module (PBM)", "Нет связи с блоком стояночного тормоза (PBM)"),
 "U0129": ("Lost communication with brake system control module A", "Нет связи с блоком тормозной системы A"),
 "U012A": ("Lost communication with vehicle dynamics domain master (VDDM)", "Нет связи с блоком динамики автомобиля (VDDM)"),
 "U0131": ("Lost communication with power steering control module A", "Нет связи с блоком электроусилителя руля A"),
 "U0137": ("Lost communication with trailer module (TRM)", "Нет связи с блоком прицепа (TRM)"),
 "U0140": ("Lost communication with central electronic module (CEM)", "Нет связи с центральным электронным блоком (CEM)"),
 "U0151": ("Lost communication with supplementary restraint system (SRS)", "Нет связи с блоком подушек безопасности (SRS)"),
 "U0155": ("Lost communication with driver information module (DIM)", "Нет связи с комбинацией приборов (DIM)"),
 "U015C": ("Lost communication with automated driving system control module A", "Нет связи с блоком автоматизированного вождения A"),
 "U0168": ("Lost communication with active safety domain master (ASDM)", "Нет связи с блоком активной безопасности (ASDM)"),
 "U0422": ("Invalid data received from body control module", "Неверные данные от блока кузова"),
 "U3000": ("Control module", "Блок управления (сам блок)"),
 "U3003": ("Battery voltage (module supply)", "Напряжение питания блока (12 В)"),
 "U3006": ("Control module input power +30A", "Питание блока, вход +30A (постоянный плюс АКБ)"),
 "U3007": ("Control module input power +30B", "Питание блока, вход +30B (постоянный плюс АКБ)"),
 "U3510": ("Control module missing calibration", "У блока нет калибровки"),
}
NOTES = {
 "P0D27": ("Usually caused outside the car: a weak or overloaded AC supply, extension lead or charging station. Stored only: nothing to do if AC charging works.",
           "Чаще всего причина вне машины: слабая или перегруженная сеть, удлинитель, станция переменного тока. Если код только в памяти, а зарядка от сети работает — делать ничего не нужно."),
 "P0D83": ("Set during AC charging by a supply or station fault. Stored only: nothing to do if AC charging works.",
           "Ставится при зарядке от переменного тока из-за сбоя сети или станции. Если код только в памяти, а зарядка работает — делать ничего не нужно."),
}
# Manufacturer families confirmed by public manufacturer documents and by this car's own codes.
# Positions in the Zeekr 001 2021-2023 table (Right Front Outer Sensor …); the same as the Ford/Mazda table.
PARKING_POS = {
 "B1B36": ("front outer (corner), right", "передний угловой правый"),
 "B1B38": ("front inner (centre), right", "передний центральный правый"),
 "B1B40": ("front outer (corner), left", "передний угловой левый"),
 "B1B42": ("front inner (centre), left", "передний центральный левый"),
 "B1B44": ("rear outer (corner), right", "задний угловой правый"),
 "B1B46": ("rear inner (centre), right", "задний центральный правый"),
 "B1B48": ("rear outer (corner), left", "задний угловой левый"),
 "B1B50": ("rear inner (centre), left", "задний центральный левый"),
 "B129C": ("front side, left", "передний боковой левый"),
 "B129D": ("front side, right", "передний боковой правый"),
 "B13F3": ("rear side, left", "задний боковой левый"),
 "B13F4": ("rear side, right", "задний боковой правый"),
}
PARKING_NOTE = ("Often dirt, snow or ice on the sensor. If the code is not active now the sensor works: cleaning is enough.",
                "Часто причина — грязь, снег или лёд на датчике. Если код сейчас не активен, датчик работает: достаточно очистить датчики.")

def row(code, en, ru, source, note=None, modules=None):
    r = {"id": code, "code": code, "en": en, "ru": ru, "source": source, "status": "verified"}
    if modules: r["modules"] = modules
    if note: r["note_en"], r["note_ru"] = note
    return r

# Stage 7: the Zeekr 001 2021-2023 table (tools/data/zeekr001-2023-dtc.csv) gives these titles in Zeekr's words.
ZEEKR_WORDING = {"U0028", "U0037", "U0064", "U0100", "U0121", "U012A", "U0128", "U0137", "U0140", "U0151", "U0155", "U0168",
                 "U3006", "U3007"}
rows = [row(c, en, ru, "zeekr001-2023-table" if c in ZEEKR_WORDING else "obdex", NOTES.get(c)) for c, (en, ru) in sorted(SAE.items())]
rows.append(row("U2300", "Central configuration (vehicle configuration data in this module)",
                "Центральная конфигурация (данные комплектации автомобиля в этом блоке)", "volvo-tj-u2300",
                ("Volvo: U2300-55/56 often appear after a software update and have no effect on operation.",
                 "У Volvo коды U2300-55/56 часто появляются после обновления ПО и не влияют на работу.")))
for code, (en, ru) in PARKING_POS.items():
    rows.append(row(code, f"Parking aid ultrasonic sensor: {en}", f"Ультразвуковой датчик парковки: {ru}",
                    "zeekr001-2023-table", PARKING_NOTE, ["WAM"]))

# rc.9: codes of this car whose meaning is in the Zeekr 001 2021-2023 table and that need a word for the owner.
QUIESCENT_NOTE = ("A record of an event, not a fault: while the car slept, a module drew more current than allowed. If the 12 V battery runs "
                  "down when parked, check a dash camera in parking mode, devices in the 12 V and USB sockets, a diagnostic adapter left "
                  "in the socket and that doors and tailgate are closed.",
                  "Запись о событии, а не поломка: пока машина спала, какой-то блок потреблял больше нормы. Если АКБ 12 В садится на "
                  "стоянке — проверьте запись видеорегистратора на стоянке, устройства в розетках 12 В и USB, оставленный "
                  "диагностический адаптер и что двери и багажник закрыты.")
rows.append(row("U1020", "Quiescent current too high in any ECU", "Слишком высокий ток покоя у одного из блоков",
                "zeekr001-2023-table", QUIESCENT_NOTE))
rows.append(row("U1022", "ECU quiescent current too high, no network communication requested",
                "Ток покоя блока слишком высокий, хотя сетевая связь не запрошена", "zeekr001-2023-table", QUIESCENT_NOTE))
rows.append(row("B1185", "Foreign component detection", "Обнаружен посторонний (неоригинальный) компонент", "zeekr001-2023-table",
                ("A part did not pass its authenticity or pairing check. If a camera, radar or windscreen was replaced, ask the "
                 "workshop whether the new part was paired (dealer software).",
                 "Деталь не прошла проверку подлинности или привязки. Если меняли камеру, радар или лобовое стекло — уточните "
                 "у сервиса, сделана ли привязка новой детали (дилерская программа).")))

out = sys.argv[1]
with open(out, "w", encoding="utf-8") as f:
    f.write("# Built by tools/build-zeekr-dtc.py — DTC meanings with confidence above 90 % (stage 7, trip 3).\n")
    for r in rows:
        f.write(f"- id: {json.dumps(r['id'])}\n")
        for k, v in r.items():
            if k == "id": continue
            f.write(f"  {k}: {json.dumps(v, ensure_ascii=False)}\n")
print(len(rows))
