;;; ZKRACENI - graficke zkraceni kolejnic v oblouku
;;; Nacteni: APPLOAD -> zkraceni.lsp, pak prikaz ZKRACENI
;;; Vykres v metrech (1 jednotka = 1 m), meritko delek 1:1000, vysek 1:10
;;; -> 1 mm zkraceni = 0.1 jednotky svisle

(vl-load-com)

(defun zk:getr (msg def / v)
  (setq v (getreal (strcat msg " <" (rtos def 2 3) ">: ")))
  (if v v def)
)

;; povinne cislo bez vychozi hodnoty
(defun zk:req (msg)
  (initget 1)
  (getreal msg)
)

;; cislo s desetinnou carkou, nuly na konci se doplni rucne (24,900 ne 24,9)
(defun zk:num (v dec / s p)
  (setq s (rtos v 2 dec))
  (if (> dec 0)
    (progn
      (if (not (setq p (vl-string-search "." s)))
        (setq s (strcat s ".") p (1- (strlen s)))
      )
      (while (< (- (strlen s) p 1) dec) (setq s (strcat s "0")))
    )
  )
  (vl-string-translate "." "," s)
)

;; bod podle staniceni a svisle souradnice grafu
(defun zk:p (sta y) (list (+ (car org) (- sta xa)) (+ (cadr org) y) 0.0))

(defun zk:line (p1 p2 lay col)
  (entmake (list '(0 . "LINE") (cons 8 lay) (cons 62 col) (cons 10 p1) (cons 11 p2)))
)

;; text zarovnany na stred
(defun zk:txt (p s h lay)
  (entmake (list '(0 . "TEXT") (cons 8 lay) (cons 10 p) (cons 11 p)
                 (cons 40 h) (cons 1 s) '(72 . 1) '(73 . 2)))
)

;; text zarovnany vlevo
(defun zk:txtl (p s h lay)
  (entmake (list '(0 . "TEXT") (cons 8 lay) (cons 10 p) (cons 40 h) (cons 1 s)))
)

;; linearni kota (a, b, umisteni kotovaci cary ve WCS), opt "_H" nebo "_V", txt = prepsany text nebo nil
(defun zk:dim (a b loc opt txt)
  (command "_.DIMLINEAR" "_non" (trans a 0 1) "_non" (trans b 0 1) opt)
  (if txt (command "_T" txt))
  (command "_non" (trans loc 0 1))
)

(defun zk:ceil (a) (if (equal a (fix a) 1e-9) (fix a) (1+ (fix a))))

;; teoreticke zkraceni [mm] v miste staniceni (souctova cara SP-SP)
(defun zk:z (sta)
  (cond ((<= sta sp1) 0.0)
        ((>= sta sp2) dmm)
        (T (* (- sta sp1) (/ 1500.0 r))))
)

(defun c:ZKRACENI (/ ob zp1 kp1 ko kp2 r st0 dl stp smax org xa xb sp1 sp2 lc dmm
                     i1 i2 i xs xe zt cum s bs best dev maxdev res ky th yd y0 rh hw
                     yt k item notes dv ch *error*)
  (defun *error* (m)
    (if dv (foreach k dv (setvar (car k) (cdr k))))
    (princ m)
    (princ)
  )
  (initget 7)
  (setq ob (itoa (getint "\nCislo oblouku (do nadpisu): ")))
  (setq zp1 (zk:req "\nStaniceni ZP (zacatek 1. prechodnice) [m]: ")
        kp1 (zk:req "\nStaniceni KP = ZO (zacatek oblouku) [m]: ")
        ko  (zk:req "\nStaniceni KO = ZP (konec oblouku) [m]: ")
        kp2 (zk:req "\nStaniceni KP (konec 2. prechodnice) [m]: ")
  )
  (initget 7)
  (setq r (getreal "\nPolomer oblouku R [m]: "))
  (if (not (and (<= zp1 kp1) (< kp1 ko) (<= ko kp2)))
    (progn
      (princ "\n!!! Staniceni musi jit po sobe: ZP <= KP=ZO < KO=ZP <= KP. Zkontroluj zadani.")
      (exit)
    )
  )
  (setq st0  (zk:getr "\nStaniceni zacatku poli kolejnic" 0.0)
        dl   (zk:getr "\nDelka kolejnice [m]" 25.0)
        stp  (zk:getr "\nKrok zkraceni [mm]" 50.0)
        smax (zk:getr "\nNejvetsi zkraceni jedne kolejnice [mm]" 100.0)
  )
  (setq org (getpoint "\nBod pro umisteni grafu (levy konec osy): "))
  (if org
    (progn
      (setq org (trans org 1 0))
      (setq sp1 (/ (+ zp1 kp1) 2.0)
            sp2 (/ (+ ko kp2) 2.0)
            lc  (- sp2 sp1)
            dmm (/ (* 1500.0 lc) r)
            i1  (fix (/ (- zp1 st0) dl))
            i2  (zk:ceil (/ (- kp2 st0) dl))
            xa  (+ st0 (* i1 dl))
            xb  (+ st0 (* i2 dl))
            ky  0.1
            th  2.0
            yd  (* dmm ky)
      )

      ;; osa a styky
      (zk:line (zk:p xa 0) (zk:p xb 0) "ZKR_OSA" 7)
      (setq i i1)
      (while (<= i i2)
        (setq xs (+ st0 (* i dl)))
        (zk:line (zk:p xs -1) (zk:p xs 1) "ZKR_OSA" 7)
        (setq i (1+ i))
      )

      ;; schodovita cara skutecneho zkraceni
      (setq cum 0.0 maxdev 0.0 res nil i i1)
      (while (< i i2)
        (setq xs (+ st0 (* i dl))
              xe (+ xs dl)
              zt (zk:z xe)
              best nil
              bs 0.0
              s 0.0
        )
        (while (<= s (+ smax 1e-6))
          (setq dev (abs (- (+ cum s) zt)))
          (if (or (null best) (< dev (- best 1e-6))) (setq best dev bs s))
          (setq s (+ s stp))
        )
        (zk:line (zk:p xs (* cum ky)) (zk:p xe (* cum ky)) "ZKR_SCHODY" 3)
        (if (> bs 0)
          (zk:line (zk:p xe (* cum ky)) (zk:p xe (* (+ cum bs) ky)) "ZKR_SCHODY" 3)
        )
        (setq cum (+ cum bs))
        (if (> best maxdev) (setq maxdev best))
        (setq res (cons (list (1+ i) xs xe bs cum) res))
        (setq i (1+ i))
      )
      (setq res (reverse res))

      ;; souctova cara zkraceni a tolerance +-25 mm
      (zk:line (zk:p xa 0) (zk:p sp1 0) "ZKR_SOUCT" 1)
      (zk:line (zk:p sp1 0) (zk:p sp2 yd) "ZKR_SOUCT" 1)
      (zk:line (zk:p sp2 yd) (zk:p xb yd) "ZKR_SOUCT" 1)
      (foreach k (list (* 25 ky) (* -25 ky))
        (zk:line (zk:p xa k) (zk:p sp1 k) "ZKR_TOL" 8)
        (zk:line (zk:p sp1 k) (zk:p sp2 (+ yd k)) "ZKR_TOL" 8)
        (zk:line (zk:p sp2 (+ yd k)) (zk:p xb (+ yd k)) "ZKR_TOL" 8)
      )
      (zk:txtl (zk:p (+ sp2 2) (+ yd 4)) (strcat "D = " (zk:num dmm 0) " mm") th "ZKR_TEXT")

      ;; hlavni body
      (foreach item (list (list "ZP" zp1) (list "SP" sp1) (list "KP=ZO" kp1)
                          (list "KO=ZP" ko) (list "SP" sp2) (list "KP" kp2))
        (zk:line (zk:p (cadr item) 0) (zk:p (cadr item) (+ yd 6)) "ZKR_OSA" 8)
        (zk:txt (zk:p (cadr item) (+ yd 8)) (car item) th "ZKR_TEXT")
        (zk:txt (zk:p (cadr item) -3) (zk:num (cadr item) 2) 1.5 "ZKR_TEXT")
      )

      ;; koty (vlastni hladina a nastaveni, puvodni hodnoty se na konci vrati)
      (setq dv (mapcar '(lambda (v) (cons v (getvar v)))
                 '("DIMSCALE" "DIMTXT" "DIMASZ" "DIMEXO" "DIMEXE" "DIMGAP" "DIMDEC"
                   "DIMDSEP" "DIMZIN" "DIMTAD" "DIMTIH" "DIMTOH" "DIMLFAC" "CLAYER" "CMDECHO")))
      (if (not (tblsearch "LAYER" "ZKR_KOTY"))
        (entmake '((0 . "LAYER") (100 . "AcDbSymbolTableRecord") (100 . "AcDbLayerTableRecord")
                   (2 . "ZKR_KOTY") (70 . 0) (62 . 4) (6 . "Continuous")))
      )
      (setvar "CMDECHO" 0)
      (setvar "CLAYER" "ZKR_KOTY")
      (mapcar 'setvar
              '("DIMSCALE" "DIMTXT" "DIMASZ" "DIMEXO" "DIMEXE" "DIMGAP" "DIMDEC"
                "DIMDSEP" "DIMZIN" "DIMTAD" "DIMTIH" "DIMTOH" "DIMLFAC")
              (list 1.0 1.8 1.2 0.5 0.8 0.4 2 "," 0 1 0 0 1.0))
      ;; 1. rada: zacatek poli - ZP - SP - SP - KP - konec poli
      (setq ch (list xa zp1 sp1 sp2 kp2 xb))
      (while (cdr ch)
        (if (> (- (cadr ch) (car ch)) 0.01)
          (zk:dim (zk:p (car ch) -4.5) (zk:p (cadr ch) -4.5)
                  (zk:p (/ (+ (car ch) (cadr ch)) 2.0) -8.0) "_H"
                  (if (and (equal (car ch) sp1 1e-6) (equal (cadr ch) sp2 1e-6)) "L = <> m" nil))
        )
        (setq ch (cdr ch))
      )
      ;; 2. rada: pole kolejnic
      (setq i i1)
      (while (< i i2)
        (setq xs (+ st0 (* i dl)))
        (zk:dim (zk:p xs -4.5) (zk:p (+ xs dl) -4.5) (zk:p (+ xs (/ dl 2.0)) -13.0) "_H" nil)
        (setq i (1+ i))
      )
      ;; 3. rada: celkem od zacatku poli po KP
      (zk:dim (zk:p xa -4.5) (zk:p kp2 -4.5) (zk:p (/ (+ xa kp2) 2.0) -18.0) "_H" nil)
      ;; svisle koty zkraceni vpravo
      (zk:dim (zk:p xb 0) (zk:p xb yd) (zk:p (+ xb 5) (/ yd 2.0)) "_V"
              (strcat "D = " (zk:num dmm 1) " mm"))
      (zk:dim (zk:p xb 0) (zk:p xb (* cum ky)) (zk:p (+ xb 10) (/ yd 2.0)) "_V"
              (strcat "D graf. = " (zk:num cum 1) " mm"))
      (foreach k dv (setvar (car k) (cdr k)))
      (setq dv nil)

      ;; tabulka
      (setq y0 -22.0 rh 6.0 hw 34.0)
      (setq k 0)
      (while (<= k 4)
        (zk:line (zk:p (- xa hw) (- y0 (* k rh))) (zk:p xb (- y0 (* k rh))) "ZKR_TAB" 7)
        (setq k (1+ k))
      )
      (zk:line (zk:p (- xa hw) y0) (zk:p (- xa hw) (- y0 (* 4 rh))) "ZKR_TAB" 7)
      (setq i i1)
      (while (<= i i2)
        (setq xs (+ st0 (* i dl)))
        (zk:line (zk:p xs y0) (zk:p xs (- y0 (* 4 rh))) "ZKR_TAB" 7)
        (setq i (1+ i))
      )
      (setq k 0)
      (foreach s (list "POLE \\U+010C\\U+00CDSLO"
                       "VN\\U+011AJ\\U+0160\\U+00CD P\\U+00C1S"
                       "VNIT\\U+0158N\\U+00CD P\\U+00C1S"
                       "ZKR\\U+00C1CEN\\U+00CD [mm]")
        (zk:txtl (zk:p (- xa hw -1) (- y0 (* (+ k 0.5) rh) 1.0)) s th "ZKR_TAB")
        (setq k (1+ k))
      )
      (foreach item res
        (setq xs (/ (+ (nth 1 item) (nth 2 item)) 2.0))
        (zk:txt (zk:p xs (- y0 (* 0.5 rh))) (itoa (nth 0 item)) 1.8 "ZKR_TAB")
        (zk:txt (zk:p xs (- y0 (* 1.5 rh))) (zk:num dl 3) 1.8 "ZKR_TAB")
        (zk:txt (zk:p xs (- y0 (* 2.5 rh))) (zk:num (- dl (/ (nth 3 item) 1000.0)) 3) 1.8 "ZKR_TAB")
        (zk:txt (zk:p xs (- y0 (* 3.5 rh))) (zk:num (nth 4 item) 0) 1.8 "ZKR_TAB")
      )

      ;; popis a nadpis
      (setq yt (+ yd 14)
            notes (list
              "M\\U+011B\\U+0159\\U+00EDtko d\\U+00E9lek 1:1000, v\\U+00FD\\U+0161ek 1:10"
              (strcat "Max. odchylka od sou\\U+010Dtov\\U+00E9 \\U+010D\\U+00E1ry = " (zk:num maxdev 0) " mm (dovoleno 25 mm)")
              (strcat "D graficky = " (zk:num cum 0) " mm, rozd\\U+00EDl = " (zk:num (abs (- dmm cum)) 0) " mm")
              (strcat "D = 1,5 x L / R = 1,5 x " (zk:num lc 2) " / " (zk:num r 0) " = " (zk:num dmm 0) " mm")
              (strcat "L (SP-SP) = " (zk:num lc 2) " m")
              (strcat "R = " (zk:num r 0) " m")
            )
            k 0
      )
      (foreach s notes
        (zk:txtl (zk:p xa (+ yt (* k 3.5))) s th "ZKR_TEXT")
        (setq k (1+ k))
      )
      (zk:txtl (zk:p xa (+ yt (* k 3.5) 3)) (strcat "GRAFICK\\U+00C9 ZKR\\U+00C1CEN\\U+00CD KOLEJNIC - OBLOUK " ob) 4.0 "ZKR_TEXT")

      (princ (strcat "\nL = " (zk:num lc 2) " m, D vypocet = " (zk:num dmm 0)
                     " mm, D graficky = " (zk:num cum 0) " mm, max. odchylka = "
                     (zk:num maxdev 0) " mm"))
      (if (> maxdev 25.0)
        (princ "\n!!! Odchylka je vetsi nez 25 mm - zvys nejvetsi zkraceni (napr. 150 mm).")
      )
    )
  )
  (princ)
)

(princ "\nZKRACENI nacteno - spust prikazem ZKRACENI")
(princ)
