// wwwroot/js/smart-mail.js - חלק 1 (זיהוי ת"ז חכם + למידה מתיקונים)

function getLearnedRules() {
    try {
        return JSON.parse(localStorage.getItem('assuta_smart_rules') || '{"depts":{},"ignoredTokens":[]}');
    } catch {
        return { depts: {}, ignoredTokens: [] };
    }
}

function saveLearnedRule(senderOrKeyword, deptId) {
    if (!senderOrKeyword || !deptId) return;
    const rules = getLearnedRules();
    if (!rules.depts) rules.depts = {};
    rules.depts[senderOrKeyword.toLowerCase().trim()] = deptId;
    localStorage.setItem('assuta_smart_rules', JSON.stringify(rules));
}

// למידה ממספרים שהמשתמש מחק ידנית מתיבת הרכבים (כדי שלא יזוהו שוב כרכב)
function learnRemovedCars(parsedCarsStr, finalCarsStr) {
    const parsedList = (parsedCarsStr || '').split(',').map(s => s.trim()).filter(Boolean);
    const finalList = (finalCarsStr || '').split(',').map(s => s.trim()).filter(Boolean);
    const removed = parsedList.filter(c => !finalList.includes(c));
    if (removed.length === 0) return;

    const rules = getLearnedRules();
    if (!rules.ignoredTokens) rules.ignoredTokens = [];
    removed.forEach(token => {
        if (!rules.ignoredTokens.includes(token)) rules.ignoredTokens.push(token);
    });
    localStorage.setItem('assuta_smart_rules', JSON.stringify(rules));
}

// בדיקת ספרת ביקורת של תעודת זהות ישראלית
function isValidIsraeliId(idStr) {
    const clean = String(idStr || '').replace(/\D/g, '');
    if (clean.length < 5 || clean.length > 9) return false;
    const padded = clean.padStart(9, '0');
    let sum = 0;
    for (let i = 0; i < 9; i++) {
        let num = Number(padded[i]) * ((i % 2) + 1);
        if (num > 9) num -= 9;
        sum += num;
    }
    return sum % 10 === 0;
}

let lastDetectedSenderKey = null;
let lastParsedSnapshot = null;

function parseAssutaEmail(rawText) {
    const rules = getLearnedRules();
    const ignored = rules.ignoredTokens || [];

    let text = rawText
        .replace(/לא נבחר אף פריט[\s\S]*?דואר נכנס/g, '')
        .replace(/בברכה אסף בכר[\s\S]*?asuta-parking@ipi\.co\.il/g, '')
        .replace(/<="" div="">/g, '');

    const lines = text.split(/\r?\n/).map(l => l.trim()).filter(Boolean);

    let fullName = '';
    let idNumber = '';

    // 1. חילוץ שם ותעודת זהות מתוך שורת הנושא
    for (const line of lines) {
        const subjMatch = line.match(/^(?:Subject|נושא)\s*:\s*(.+)$/i);
        if (subjMatch) {
            let subj = subjMatch[1]
                .replace(/^(?:Fwd|FW|Re|הועבר|תשובה)\s*:\s*/gi, '')
                .replace(/^(?:Fwd|FW|Re|הועבר|תשובה)\s*:\s*/gi, '')
                .trim();

            // אם יש מספר של 8-9 ספרות בנושא -> נזהה אותו כת"ז
            const subjIdMatch = subj.match(/\b(\d{8,9})\b/);
            if (subjIdMatch && !idNumber) {
                idNumber = subjIdMatch[1];
            }

            subj = subj
                .replace(/(?:בקשת\s*חניה|אישור\s*חניה|מנוי\s*חניה|חניה\s*עבור|הארכת\s*תוקף|עדכון\s*רכב|מנוי\s*חדש)/g, '')
                .replace(/\b\d{5,10}\b/g, '')
                .replace(/[-–—]/g, ' ')
                .replace(/\s+/g, ' ')
                .trim();
            if (subj.length >= 2) fullName = subj;
        }
    }

    // 2. זיהוי מחלקה ושולח מקורי (כולל "מאת" ו"עותק")
    let detectedDeptHint = '';
    lastDetectedSenderKey = null;
    for (const line of lines) {
        const fromMatch = line.match(/^(?:מאת|From|עותק|CC)\s*:\s*([^<]+)/i);
        if (fromMatch) {
            const senderName = fromMatch[1].trim();
            if (!senderName.includes('Parking') && !senderName.includes('חניון') && !senderName.includes('חשבון זמני')) {
                detectedDeptHint = senderName.replace(/רמת החייל/g, '').replace(/אסותא/g, '').trim();
                lastDetectedSenderKey = detectedDeptHint;
            }
        }
        const sigDeptMatch = line.match(/מחלקת\s+([א-ת\s"'-]+)/);
        if (sigDeptMatch && !detectedDeptHint) {
            detectedDeptHint = sigDeptMatch[1].trim();
            lastDetectedSenderKey = detectedDeptHint;
        }
    }

    // 3. חילוץ תאריך סיום
    let endDateIso = '';
    const yearMatch = text.match(/\b(202\d)\b/);
    const refYear = yearMatch ? Number(yearMatch[1]) : new Date().getFullYear();

    const rangeMatch = text.match(/(\d{1,2})[./](\d{1,2})(?:[./](\d{2,4}))?\s*[-–—]\s*(\d{1,2})[./](\d{1,2})(?:[./](\d{2,4}))?/);
    if (rangeMatch) {
        const endDay = rangeMatch[4].padStart(2, '0');
        const endMonth = rangeMatch[5].padStart(2, '0');
        let endYear = rangeMatch[6] ? Number(rangeMatch[6]) : refYear;
        if (endYear < 100) endYear += 2000;
        endDateIso = `${endYear}-${endMonth}-${endDay}`;
    } else {
        const bodyWithoutHeaders = lines
            .filter(l => !/^(?:Date|תאריך|נשלח|Sent)\s*:/i.test(l) && !/בדצמ|בינו|בפבר|במרץ|באפר|במאי|ביוני|ביולי|באוג|בספט|באוק|בנוב/.test(l))
            .join('\n');
        const singleDateMatch = bodyWithoutHeaders.match(/(\d{1,2})[./](\d{1,2})[./](20\d{2})/);
        if (singleDateMatch) {
            endDateIso = `${singleDateMatch[3]}-${singleDateMatch[2].padStart(2, '0')}-${singleDateMatch[1].padStart(2, '0')}`;
        }
    }

    // 4. חילוץ טלפון נייד
    let mobilePhone = '';
    const phoneMatches = text.match(/\b05\d[-]?\d{7}\b/g);
    if (phoneMatches && phoneMatches.length > 0) mobilePhone = phoneMatches[0];

    // 5. חילוץ תעודת זהות ומספרי רכב מגוף המייל
    let carNumbers = [];
    const bodyLinesOnly = lines.filter(l => !/^(?:Subject|נושא)\s*:/i.test(l)).join('\n');
    const textNoPhones = bodyLinesOnly
        .replace(/(?:טל['"]?|נייד|פקס|Tel|Fax)\s*:?\s*[\d\-/]+/gi, '')
        .replace(/\b0\d[-]?\d{7}\b/g, '');

    // חיפוש מפורש של ת"ז בגוף המייל (למשל: ת"ז 13001649)
    const explicitIdMatch = textNoPhones.match(/(?:ת["״']?ז|תעודת\s*זהות|זהות)\s*:?\s*(\d{7,9})/i);
    if (explicitIdMatch) {
        idNumber = explicitIdMatch[1];
    }

    // חיפוש מפורש של רכב בגוף המייל (למשל: רכב 55448102)
    const explicitCarMatches = [...textNoPhones.matchAll(/(?:רכב|לוחית|מס['"]?\s*רכב)\s*:?\s*(\d{2,3}[-]?\d{2,3}[-]?\d{2,3})/gi)];
    for (const m of explicitCarMatches) {
        const cleanCar = m[1].replace(/-/g, '');
        if ((cleanCar.length === 7 || cleanCar.length === 8) && !ignored.includes(cleanCar) && !carNumbers.includes(cleanCar)) {
            carNumbers.push(cleanCar);
        }
    }

    // לוחיות עם מקפים
    const dashedPlates = textNoPhones.match(/\b(?:\d{2}-\d{3}-\d{2}|\d{3}-\d{2}-\d{3})\b/g);
    if (dashedPlates) {
        dashedPlates.forEach(p => {
            const clean = p.replace(/-/g, '');
            if (!ignored.includes(clean) && !carNumbers.includes(clean)) carNumbers.push(clean);
        });
    }

    // מספרים כלליים בגוף המייל (7-9 ספרות)
    const numTokens = textNoPhones.match(/\b\d{7,9}\b/g) || [];
    for (const num of numTokens) {
        if (num === idNumber || carNumbers.includes(num) || ignored.includes(num)) continue;

        if (num.length === 9) {
            if (!idNumber) idNumber = num;
        } else if (num.length === 8 && !idNumber && isValidIsraeliId(num) && carNumbers.length > 0) {
            // מספר 8 ספרות תקין כת"ז כשכבר נמצא רכב אחר
            idNumber = num;
        } else if (num.length === 7 || num.length === 8) {
            carNumbers.push(num);
        }
    }

    const result = {
        fullName,
        idNumber,
        mobilePhone,
        cars: carNumbers.join(', '),
        firstCar: carNumbers[0] || '',
        endDateIso,
        detectedDeptHint
    };

    lastParsedSnapshot = { ...result };
    return result;
}






// wwwroot/js/smart-mail.js - חלק 2 (מתוקן)

function matchDepartmentId(hint, allDepts) {
    if (!allDepts || allDepts.length === 0) return '';
    const rules = getLearnedRules();
    const deptRules = rules.depts || {};
    const key = (hint || '').toLowerCase().trim();

    if (key && deptRules[key]) return deptRules[key];
    if (!key) return '';

    const matches = allDepts.filter(d => d.name.toLowerCase().includes(key));
    if (matches.length === 1) return matches[0].departmentId;
    if (matches.length > 1) {
        const assutaMatch = matches.find(d => d.name.includes('אסותא'));
        return assutaMatch ? assutaMatch.departmentId : matches[0].departmentId;
    }
    return '';
}

async function processSmartMail() {
    const raw = document.getElementById('rawMailInput').value.trim();
    const status = document.getElementById('smartMailStatus');

    if (!raw) {
        status.className = 'status err';
        status.textContent = 'נא להדביק תוכן של מייל לפני הניתוח';
        return;
    }

    status.className = 'status ok';
    status.style.background = '#e0f2fe';
    status.style.color = '#0369a1';
    status.textContent = 'מנתח את המייל ובודק אם המנוי כבר קיים במערכת...';

    const parsed = parseAssutaEmail(raw);
    const allDepts = await loadDepartments();
    const matchedDeptId = matchDepartmentId(parsed.detectedDeptHint, allDepts);

    try {
        const res = await fetch('/smart-parse-check', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
                fullName: parsed.fullName,
                idNumber: parsed.idNumber,
                carNumber: parsed.firstCar
            })
        });

        const checkData = res.ok ? await res.json() : { found: false };

        if (checkData.found && checkData.matches && checkData.matches.length > 0) {
            await showPage('search');
            document.getElementById('searchTerm').value = parsed.fullName || parsed.firstCar;
            renderSmartUpdateTable(checkData.matches, parsed, matchedDeptId, allDepts);
            showFloatingToast('✨ זוהה מנוי קיים! השדות עודכנו מהמייל — בדוק ולחץ "עדכן"', false);
        } else {
            await showPage('newMember');
            document.getElementById('Name').value = parsed.fullName || '';
            document.getElementById('iden').value = parsed.idNumber || '';
            document.getElementById('Phone').value = parsed.mobilePhone || '';
            document.getElementById('LP').value = parsed.cars || '';
            if (parsed.endDateIso) document.getElementById('EndDate').value = parsed.endDateIso;
            if (matchedDeptId) document.getElementById('NewDept').value = matchedDeptId;

            const deptSelect = document.getElementById('NewDept');
            deptSelect.onchange = () => {
                if (lastDetectedSenderKey) {
                    saveLearnedRule(lastDetectedSenderKey, deptSelect.value);
                    showFloatingToast('🧠 נלמד! בפעם הבאה מייל מ-"' + lastDetectedSenderKey + '" יוגדר אוטומטית למחלקה זו');
                }
            };

            const newStatus = document.getElementById('newMemberStatus');
            newStatus.className = 'status ok';
            newStatus.textContent = '✨ הפרטים חולצו מהמייל בהצלחה! בדוק שהכל תקין ולחץ "שמור מנוי".';
        }
    } catch {
        status.className = 'status err';
        status.textContent = 'שגיאת תקשורת בעת בדיקת המנוי';
    }
}

function renderSmartUpdateTable(matches, parsed, matchedDeptId, allDepts) {
    const resultsDiv = document.getElementById('searchResults');
    const statusDiv = document.getElementById('searchStatus');
    statusDiv.className = 'status ok';
    statusDiv.textContent = '✨ המנוי אותר במערכת! הנתונים מהמייל הוזנו לשורה — בדוק ולחץ "עדכן".';

    resultsDiv.innerHTML = '';
    const wrapper = document.createElement('div');
    wrapper.className = 'table-wrapper';
    const table = document.createElement('table');
    const thead = document.createElement('thead');
    const headRow = document.createElement('tr');
    ['שם מלא', 'ת"ז', 'טלפון', 'מספרי רכב', 'מחלקה', 'תוקף', 'פעולות'].forEach(t => {
        const th = document.createElement('th');
        th.textContent = t;
        headRow.appendChild(th);
    });
    thead.appendChild(headRow);
    table.appendChild(thead);

    const tbody = document.createElement('tbody');
    matches.forEach((member, idx) => {
        const tr = document.createElement('tr');
        tr.id = 'row-' + idx;
        const fullName = ((member.name || '') + ' ' + (member.lastName || '')).trim();
        const phoneVal = parsed.mobilePhone || member.phoneNumber || '';

        const existingCars = (member.cars || '').split(',').map(c => c.trim()).filter(Boolean);
        const mailCars = (parsed.cars || '').split(',').map(c => c.trim()).filter(Boolean);
        mailCars.forEach(c => { if (!existingCars.includes(c)) existingCars.push(c); });
        const mergedCars = existingCars.join(', ');

        const finalDate = parsed.endDateIso || toIsoDate(member.membershipEndDate);
        const finalDeptId = matchedDeptId || member.departmentId;

        tr.appendChild(makeCellInput('name-' + idx, 'text', fullName, 'col-primary'));
        tr.appendChild(makeCellInput('tz-' + idx, 'text', member.idNumber || parsed.idNumber, 'col-secondary'));
        tr.appendChild(makeCellInput('phone-' + idx, 'text', phoneVal, 'col-secondary'));
        tr.appendChild(makeCellInput('cars-' + idx, 'text', mergedCars, 'col-primary'));
        tr.appendChild(makeDeptSelect('dept-' + idx, finalDeptId, member.departmentName, allDepts));
        tr.appendChild(makeCellInput('date-' + idx, 'date', finalDate, 'col-secondary'));

        if (parsed.endDateIso) tr.querySelector('#date-' + idx).style.background = '#fef9c3';
        if (parsed.cars) tr.querySelector('#cars-' + idx).style.background = '#fef9c3';

        const deptSel = tr.querySelector('#dept-' + idx);
        deptSel.onchange = () => {
            if (lastDetectedSenderKey) {
                saveLearnedRule(lastDetectedSenderKey, deptSel.value);
                showFloatingToast('🧠 נלמד! מחלקה עודכנה בזיכרון עבור "' + lastDetectedSenderKey + '"');
            }
        };

        const actionsTd = document.createElement('td');
        const actionsBox = document.createElement('div');
        actionsBox.className = 'actions-cell';

        const btnUpdate = document.createElement('button');
        btnUpdate.className = 'btn-update';
        btnUpdate.textContent = '\u{1F4BE} עדכן';
        btnUpdate.onclick = () => updateMember(idx, member.registeredMemberId);

        const btnDelete = document.createElement('button');
        btnDelete.className = 'btn-delete';
        btnDelete.textContent = '\u{1F5D1} מחק';
        btnDelete.onclick = () => deleteMember(idx, member.registeredMemberId);

        const btnHistory = document.createElement('button');
        btnHistory.className = 'btn-history';
        btnHistory.title = 'היסטוריית מעברים במחסום';
        btnHistory.textContent = '\u{1F552}';
        btnHistory.onclick = () => showMemberHistory(idx, member.registeredMemberId);

        actionsBox.append(btnUpdate, btnDelete, btnHistory);
        actionsTd.appendChild(actionsBox);
        tr.appendChild(actionsTd);
        tbody.appendChild(tr);
    });

    table.appendChild(tbody);
    wrapper.appendChild(table);
    resultsDiv.appendChild(wrapper);
}
