# NIBRS offense lookup table

Transcribed from section 2.5 (Offense Lookup Table) of the FBI 2023.0 NIBRS User Manual (06/30/2023).
The table maps common crime names and statute titles to the NIBRS group (A or B), crime category and offense code they are reported under.

## How to use the table

Condensed from the manual's introduction to section 2.5 and the table's footnote:

- Classify the offenses in an incident under the agency's own offense definitions first, then look each one up here to determine whether it is a Group A or Group B offense in NIBRS.
- Each row gives a type of crime, whether it is a Group A or Group B offense, and the NIBRS crime category covering it. The manual's example: Abduction is listed as a Group A offense covered by the crime category Kidnapping/Abduction.
- "Other offenses may have been committed" is the manual's reminder on crimes most likely to involve companion offenses.
- An asterisk marks offenses for federal and tribal agency reporting only. The manual's footnote reads "*Denotes offenses for federal and tribal LEA reporting only".
- Section 2.4 of the manual presents the table as an aid to classifying offenses, alongside the Group A and Group B offense definitions and explanations (see `offense-definitions.md`).

## Reading notes

- The four columns are the manual's: Offense; Group A or B; Corresponding NIBRS crime category and notes; NIBRS Offense Code. Rows are in the manual's alphabetical order.
- Offense 11D is written as Criminal Sexual Contact (called "Fondling" in the 2023.0 manual), the name given to it by the FBI 2025.0 NIBRS Technical Specification. The manual's own row for that term keeps its alphabetical position under F.
- "Classify as ...", "Depends on circumstances" and "Other (Group B) Offense" are the manual's wording. Where the code column says "Depends on circumstances", the manual gives no single code.
- Four rows are marked "(Not a criminal offense)". The manual prints a dash in the Group column and leaves the code column empty.
- On the rows Rape By Instrumentation*, Sexual Assault With An Object* and Sodomy*, the asterisk goes with the "*Converts to 11A" note printed in the code column. <!-- VERIFY: on these three rows the asterisk appears to refer to the "*Converts to 11A" note and not to the federal and tribal footnote, source lines 3134, 3191 and 3203 -->
- Cells are as printed. In some rows the code column lists codes that the category column does not name (for example Consensual Sodomy; Disinterment, Unlawful; Driving Under the Influence (DUI)). Some crimes appear twice under inverted names with different entries (for example Assembly, Unlawful and Unlawful Assembly; Entry, Unlawful and Unlawful Entry; Commercialized Sex and Sex, Commercialized). Read both rows and the offense definitions before relying on one.
- `<!-- VERIFY: ... -->` comments mark places where the source text is unclear, with the source line number.

## Lookup table

| Offense | Group A or B | Corresponding NIBRS crime category and notes | NIBRS Offense Code |
|---|---|---|---|
| Abandonment | B | Family Offenses, Nonviolent | 90F |
| Abduction | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Abortion | B | All Other Offenses | 90Z |
| Abuse, Nonviolent | B | Family Offenses, Nonviolent or All Other Offenses | 90F or 90Z |
| Accessory After the Fact | A or B | Classify as 90Z if Group A offense is involved, as Group B offense if Group B offense is involved or 49A Harboring Escapee/Concealing from Arrest* | 90Z or Other (Group B) Offense (Depends on circumstances) or 49A |
| Accessory Before the Fact | A or B | Classify as 90Z if Group A offense involved or as substantive offense if Group B offense involved | 90Z or Other (Group B) Offense |
| Accosting | B | All Other Offenses | 90Z |
| Adulterated Food, Drugs, or Cosmetics | A or B | All Other Offenses (Other offenses may have been committed, e.g., Homicide, Aggravated or Simple Assault, or Fraud) | 90Z or Other (Group B) Offense (Depends on circumstances) |
| Adultery | B | All Other Offenses | 90Z |
| Affray | A or B | Assault Offenses or Disorderly Conduct | 13A, 13B, 13C, or 90C |
| Aiding and Abetting | A or B | Classify as 90Z if Group A offense is involved unless it is an integral component of the Group A offense such as Human Trafficking or as Group B offense if Group B offense is involved or 49A Harboring Escapee/Concealing from Arrest* <!-- VERIFY: source prints "or as Group B offense is Group B offense is involved"; read as "if Group B offense is involved", as on the Solicitation to Commit Felony row, source line 2534 --> | 64A, 64B, 90Z, or Other (Group B) Offense (Depends on circumstances) or 49A |
| Aiding Prisoner to Escape | B | All Other Offenses | 90Z |
| Air Piracy/Hijacking | A | Classify as substantive offense, e.g., Kidnapping/Abduction or Robbery | Depends on circumstances |
| Alcoholic Beverage Control (ABC) Laws | A or B | Liquor Law Violations or Commerce Violations* | 90G, 61A |
| Antitrust Law Violations | B | All Other Offenses | 90Z |
| Arson | A | Arson | 200 |
| Assault | A | Assault Offenses | 13A, 13B, or 13C |
| Assault, Aggravated | A | Assault Offenses (Aggravated Assault) | 13A |
| Assault and Battery | A | Assault Offenses (Aggravated Assault or Simple Assault) | 13A or 13B |
| Assault, Minor | A | Assault Offenses (Simple Assault) | 13B |
| Assault, Sexual | A | Rape, Sodomy, Criminal Sexual Contact, Sexual Assault With An Object, or Statutory Rape | Depends on circumstances |
| Assault, Simple | A | Assault Offenses (Simple Assault) | 13B |
| Assembly, Unlawful | B | All Other Offenses | 90Z |
| Automated Teller Machine Fraud | A | Fraud Offenses (Credit Card/Automated Teller Machine Fraud) | 26B |
| Battery | A | Assault Offenses (Aggravated Assault or Simple Assault) | 13A or 13B |
| Begging | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Bestiality | A | Animal Cruelty | 720 |
| Betting, Unlawful | A | Gambling Offenses (Betting/Wagering) <!-- VERIFY: source prints "Betting Wagering" without the slash, source line 2565 --> | 39A |
| Bigamy | B | All Other Offenses | 90Z |
| Blackmail | A | Extortion/Blackmail or Robbery if during a demand for money, property, etc., the offender confronts the victim and threatens imminent violence | 210 or 120 |
| Blasphemy | B | Disorderly Conduct | 90C |
| Blue Law Violations | B | All Other Offenses | 90Z |
| Boating Law Violations | B | All Other Offenses | 90Z |
| Bomb Threat | A | Assault Offenses (Intimidation) | 13C |
| Bombing Offenses | A | Classify same as substantive offense, e.g., Homicide, Aggravated or Simple Assault, Destruction/Damage/Vandalism of Property, or Weapon Law Violations | Depends on circumstances |
| Bookmaking | A | Gambling Offenses (Operating/Promoting/Assisting Gambling) | 39B |
| Breaking and Entering (B&E) | A | Burglary/Breaking and Entering | 220 |
| Bribery | A | Bribery | 510 |
| Bribery, Sports | A | Gambling Offenses (Sports Tampering) | 39D |
| Burglary | A | Burglary/Breaking and Entering | 220 |
| Burglary Tools, Possessing | B | All Other Offenses | 90Z |
| Buying Stolen Property | A | Stolen Property Offenses | 280 |
| Canvassing, Illegal | B | All Other Offenses | 90Z |
| Card Game, Unlawful | A | Gambling Offenses (Betting/Wagering) | 39A |
| Cargo Theft | A | Classify same as substantive offense e.g., Robbery, Motor Vehicle Theft, etc., then use Data Element 2A to indicate the offense was Cargo Theft | Depends on circumstances |
| Carjacking | A | Robbery | 120 |
| Carrying Concealed Weapon | A | Weapon Law Violations or Violation of National Firearms Act of 1934* | 520 or 521 |
| Checks, Fraudulent | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) or Other Offenses, e.g., Counterfeiting/Forgery <!-- VERIFY: the source has no closing parenthesis; it prints "Fraud Offenses (False Pretenses/Swindle/Confidence Game or Other Offenses, e.g., Counterfeiting/ Forgery", source line 2613 --> | 26A, 250 |
| Child Abuse, Nonviolent | B | Family Offenses, Nonviolent | 90F |
| Child Abuse, Violent | A | Assault Offenses | 13A, 13B, or 13C |
| Child Cruelty, Nonviolent | B | Family Offenses, Nonviolent | 90F |
| Child Cruelty, Violent | A | Assault Offenses | 13A, 13B, or 13C |
| Child Molesting | A | Sex Offenses (Criminal Sexual Contact) or Human Trafficking (Commercial Sex Acts) | 11D or 64A |
| Child Neglect | B | Family Offenses, Nonviolent | 90F |
| Civil Rights Violations | A or B | Human Trafficking, All Other Offenses, or Other Group A Offenses (Report predicate offenses, e.g., Arson, Murder, Aggravated Assault) | 64A, 64B, 90Z, or Other Offenses (Depends on circumstances) |
| Combinations in Restraint of Trade | B | All Other Offenses | 90Z |
| Commercialized Sex | A or B | Human Trafficking, Prostitution Offenses, Pornography/Obscene Material, or All Other Offenses | 64A, 40A, 40B, 40C, 370, or 90Z |
| Commercialized Vice | A or B | Human Trafficking, Prostitution Offenses, Gambling Offenses, Pornography/Obscene Material, or All Other Offenses | 64A, 40A, 40B, 40C, 370, 39A, 39B, 39C, 39D, or 90Z |
| Compounding a Felony or Misdemeanor | B | All Other Offenses | 90Z |
| Computer Crime | A or B | Classify same as substantive offense, e.g., Larceny/Theft, Embezzlement, or Fraud Offenses | Depends on circumstances |
| Concealed Weapon | A | Weapon Law Violations or Violation of National Firearm Act of 1934* | 520 or 521 |
| Conditional Release Violation | B | All Other Offenses | 90Z |
| Confidence Game | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Conflict of Interest | B | All Other Offenses | 90Z |
| Consensual Sodomy | A or B | All Other Offenses | 90Z or 36B |
| Conservation (Environment or Ecology) Laws | A or B | Destruction/Damage/Vandalism of Property or All Other Offenses | 290 or 90Z |
| Conspiracy to Commit | A or B | Classify as 90Z if Group A offense is involved or as Group B offense if Group B offense is involved | 90Z or Other (Group B) Offense (Depends on circumstances) |
| Contempt of Court | B | All Other Offenses | 90Z |
| Contract Fraud | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) or Human Trafficking | 26A, 64A, or 64B |
| Contributing to the Delinquency of a Minor | A or B | Human Trafficking or All Other Offenses (Other offenses may have been committed, e.g., Pornography/Obscene Material, Prostitution, or Liquor Law Violations) | 64A or 90Z (Depends on circumstances) |
| Conversion | A | Embezzlement | 270 |
| Corrupt Conduct by Juror | B | All Other Offenses (Other offenses may have been committed, e.g., Bribery or False Statement) | Depends on circumstances |
| Counterfeiting | A | Counterfeiting/Forgery | 250 |
| Credit Card Fraud | A | Fraud Offenses (Credit Card/Automated Teller Machine Fraud) | 26B |
| Criminal Defamation | B | All Other Offenses | 90Z |
| Criminal Libel | B | All Other Offenses | 90Z |
| Criminal Slander | B | All Other Offenses | 90Z |
| Cruelty to Animal(s) | A | Animal Cruelty | 720 |
| Cruelty to Children, Nonviolent | A or B | Assault Offenses (Intimidation), Family Offenses, Nonviolent, or All Other Offenses | 13C, 90F, or 90Z |
| Cruelty to Children, Violent | A | Assault Offenses | 13A, 13B, or 13C |
| Curfew Violations | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Damage Property | A | Destruction/Damage/Vandalism of Property | 290 |
| Deception | A | Fraud Offenses or Human Trafficking | 26A, 26B, 26C, 26D, 26E, 26F, 26G, 64A, or 64B |
| Defamation, Criminal | B | All Other Offenses | 90Z |
| Desecrating the Flag | - | (Not a criminal offense) |  |
| Desertion (familial) | B | Family Offenses, Nonviolent | 90F |
| Destroying Evidence | B | All Other Offenses | 90Z |
| Detention, Forcible | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Detention, Unlawful | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Dice Game, Unlawful | A | Gambling Offenses (Betting/Wagering) | 39A |
| Disinterment, Unlawful | A or B | All Other Offenses | 90Z, 13B, or 13C |
| Disorderly Conduct | B | Disorderly Conduct | 90C |
| Disturbing the Peace | B | Disorderly Conduct | 90C |
| Driving Under the Influence (DUI) | B | Driving Under the Influence | 09B or 90D |
| Driving While Intoxicated (DWI) | B | Driving Under the Influence | 09B or 90D |
| Drug Equipment Violations | A | Drug/Narcotic Offenses (Drug Equipment Violations) | 35B |
| Drug Offenses | A | Drug/Narcotic Offenses (Drug/Narcotic Violations) | 35A |
| Drug Paraphernalia Offenses | A | Drug/Narcotic Offenses (Drug Equipment Violations) | 35B |
| Eavesdropping | B | All Other Offenses | 90Z |
| Ecology Law Violations | B | All Other Offenses | 90Z |
| Election Law Violations | B | All Other Offenses | 90Z |
| Embezzlement | A | Embezzlement | 270 |
| Enticement | A or B | Classify as 90Z if Group A offense is involved unless it is an integral component of the Group A offense such as Human Trafficking or as Group B offense if Group B offense is involved <!-- VERIFY: source prints "or as Group B offense is Group B offense is involved"; read as "if Group B offense is involved", as on the Solicitation to Commit Felony row, source line 2739 --> | 100, 64A, 64B, 90Z, or Other (Group B) Offense (Depends on circumstances) |
| Entry, Forcible | A or B | Burglary/Breaking and Entering | 220 or 90J |
| Entry, Non-Forcible | A or B | Burglary/Breaking and Entering | 220 or 90J |
| Entry, Unlawful | A or B | Burglary/Breaking and Entering | 220 or 90J |
| Environment Law Violations | B | All Other Offenses | 90Z or 90L |
| Equipment, Drug | A | Drug/Narcotic Offenses (Drug Equipment Violations) | 35B |
| Equipment, Gambling | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Escape (Flight) | A or B | All Other Offenses or Fugitive Offenses* | 90Z, 49B, 49C |
| Espionage* | A | All Other Offenses (Other offenses may have been committed, e.g., Burglary or Larceny/Theft) or Espionage Offenses* | 103 |
| Explosives* | A | Classify same as substantive offense, e.g., Homicide, Aggravated or Simple Assault, Destruction/Damage/Vandalism of Property, Explosives*, Weapon Law Violations | Depends on circumstances |
| Extortion | A | Human Trafficking or Extortion/Blackmail | 64A, 64B, or 210 |
| Facilitation of | A or B | Classify as 90Z if Group A offense is involved unless it is an integral component of the Group A offense such as Human Trafficking or as Group B offense if Group B offense is involved <!-- VERIFY: source prints "or as Group B offense is Group B offense is involved"; read as "if Group B offense is involved", as on the Solicitation to Commit Felony row, source line 2778 --> | 64A, 64B, 90Z, or Other (Group B) Offense (Depends on circumstances) |
| Failure to Appear* | B | All Other Offenses or Failure to Appear* | 90Z or 90K |
| False Arrest | B | All Other Offenses | 90Z |
| False Citizenship* | A or B | All Other Offenses or False Citizenship* | 90Z or 30B |
| False Fire Alarm | B | All Other Offenses | 90Z |
| False Pretenses | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) or Human Trafficking | 26A, 64A, or 64B |
| False Report or Statement (furtherance of a criminal activity) | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game, Impersonation, Welfare Fraud) | 26A, 26C, 26D, 26F, 26G |
| False Report or Statement (lying about something; e.g., misrepresenting something on a form) | B | All Other Offenses | 30B or 90Z |
| Family Offenses, Nonviolent | B | Family Offenses, Nonviolent | 90F |
| Family Offenses, Violent | A | Classify same as substantive offense, e.g., Assault Offenses, Homicide Offenses, Sex Offenses | Depends on circumstances |
| Firearms Violations | A | Weapon Law Violations (Other offenses may have been committed, e.g., Aggravated Assault, Robbery, Disorderly Conduct) | Depends on circumstances |
| Fish and Game Law Violations | B | All Other Offenses | 90Z |
| Flight to Avoid Confinement, Custody, Giving Testimony, or Prosecution | B | All Other Offenses | 90Z or 49B |
| Criminal Sexual Contact (called "Fondling" in the 2023.0 manual) | A | Sex Offenses (Criminal Sexual Contact) | 11D or 13B |
| Forcible Detention | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Forcible Entry | A or B | Burglary/Breaking and Entering | 220 or 90J |
| Forgery | A | Counterfeiting/Forgery | 250 |
| Fornication (Consensual) | A or B | All Other Offenses | 36B or 90Z |
| Fraud | A | Fraud Offenses or Human Trafficking | 26A-26G, 64A, or 64B |
| Fraud, Automated Teller Machine (ATM) | A | Fraud Offenses (Credit Card/Automated Teller Machine Fraud) | 26B |
| Fraud, Contract | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Fraud, Credit Card | A | Fraud Offenses (Credit Card/Automated Teller Machine Fraud) | 26B |
| Fraud, Hacking/Computer Invasion | A | Fraud Offenses (Hacking/Computer Invasion) <!-- VERIFY: closing parenthesis missing in the source, source line 2829 --> | 26G |
| Fraud, Identity Theft | A | Fraud Offenses | 26F |
| Fraud, Mail | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Fraud, Procurement | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Fraud, Telephone | A | Fraud Offenses (Wire Fraud) | 26E |
| Fraud, Welfare | A | Fraud Offenses (Welfare Fraud) | 26D |
| Fraud, Wire | A | Fraud Offenses (Wire Fraud) | 26E |
| Frequenting a House of Prostitution | A | Prostitution Offenses (Purchasing Prostitution) or Human Trafficking (Commercial Sex Acts) | 40C or 64A |
| Fugitive | A or B | All Other Offenses, Harboring Escapee/Concealing from Arrest*, Flight to Avoid Prosecution*, Flight to Avoid Deportation* | 90Z, 49A, 49B, or 49C |
| Gambling | A | Gambling Offenses | 39A-39D |
| Gambling Devices Offenses | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Gambling Equipment Offenses | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Gambling Goods, Possession of | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Gambling Paraphernalia, Possession of | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Gaming Offenses | A | Gambling Offenses (Betting/Wagering, Operating/Promoting/Assisting Gambling, Gambling Equipment Violations) | 39A-39C |
| Harassment | B | All Other Offenses | 90Z |
| Harboring | A or B | All Other Offenses or Harboring Escapee/Concealing from Arrest* | 90Z or 49A |
| Hate Crime | A | Classify same as substantive offense, e.g., Assault, Murder, Destruction/Damage/Vandalism of Property then use Data Element 8A to specify bias motivation | Depends on circumstances |
| Health and Safety Laws (Adulterated Food, Drugs, or Cosmetics) | B | All Other Offenses (Other offenses may have been committed, e.g., Homicide, Aggravated or Simple Assault, or Fraud) | 90Z |
| Hijacking-Air Piracy | A | Classify as substantive offense, e.g., Kidnapping/Abduction or Robbery | Depends on circumstances |
| Hit and Run (Of a Person) | A or B | Assault Offenses (Aggravated Assault) or Homicide Offenses (Murder and Nonnegligent Manslaughter), if not accidental, or All Other Offenses, if accidental | 13A, 09A, or 90Z |
| Homicide | A | Homicide Offenses (Murder and Nonnegligent Manslaughter or Negligent Manslaughter) | 09A or 09B |
| Homicide, Justifiable | A | Homicide Offenses (Justifiable Homicide) | 09C |
| Hostage-Taking | A | Kidnapping/Abduction | 100 |
| House of Prostitution, Frequenting a | A | Prostitution Offenses (Purchasing Prostitution) or Human Trafficking (Commercial Sex Acts) | 40C or 64A |
| House of Prostitution, Operating a | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Human Trafficking, Commercial Sex Acts | A | Human Trafficking (Commercial Sex Acts) | 64A |
| Human Trafficking, Involuntary Servitude | A | Human Trafficking (Involuntary Servitude) | 64B |
| Immigration Law Violations (Illegal Alien Entry, False Citizenship, Smuggling Alien, etc.) | A or B | Human Trafficking, All Other Offenses, or Immigration Violations* | 64A, 64B, 90Z, 30A, 30B, 30C, 30D |
| Impersonation | A | Fraud Offenses (Impersonation) or Human Trafficking | 26C, 26F, 64A, or 64B |
| Incendiary Device Offenses | A | Classify same as substantive offenses committed, e.g., Arson, Homicide, Aggravated or Simple Assault, Weapon Law Violations, or Destruction/Damage/Vandalism of Property | Depends on circumstances |
| Incest | A | Sex Offenses | 36A |
| Indecent Exposure | B | Disorderly Conduct | 90C |
| Indecent Liberties | A | Sex Offenses (Criminal Sexual Contact) | 11D |
| Influence Peddling | A | Bribery | 510 |
| Intimidation | A | Assault Offenses (Intimidation) | 13C |
| Invasion of Privacy | B | All Other Offenses | 90Z |
| Involuntary Manslaughter | A | Homicide Offenses (Negligent Manslaughter) | 09B |
| Joyriding | A | Motor Vehicle Theft | 240 |
| Jury Tampering | B | All Other Offenses (Other offenses may have been committed, e.g., Bribery, Extortion/Blackmail, or Intimidation) | 90Z |
| Justifiable Homicide (not a crime) | A | Homicide Offenses (Justifiable Homicide) | 09C |
| Kickback | A | Bribery | 510 |
| Kidnapping | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Kidnapping, Parental | A | Kidnapping/Abduction | 100 |
| Killing | A | Homicide Offenses (Murder and Nonnegligent Manslaughter) | 09A, 09B, 09C |
| Larceny | A | Larceny/Theft Offenses | 23A-23H |
| Libel, Criminal | B | All Other Offenses | 90Z |
| Liquor Law Violations | A or B | Liquor Law Violations or Commerce Violations* | 90G, 61A |
| Littering | B | All Other Offenses | 90Z |
| Loitering | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Looting | A | Burglary/Breaking and Entering or Larceny/Theft Offenses, as appropriate | Depends on circumstances |
| Lottery, Unlawful | A | Gambling Offenses (Betting/Wagering) | 39A |
| Mail Fraud | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Malicious Mischief | A | Destruction/Damage/Vandalism of Property | 290 |
| Mandatory Release Violation | B | All Other Offenses | 90Z |
| Manslaughter, Negligent | A | Homicide Offenses | 09B |
| Manslaughter, Nonnegligent | A | Homicide Offenses (Murder and Nonnegligent Manslaughter) | 09A |
| Manslaughter, Vehicular | A or B | Homicide Offenses (Murder and Nonnegligent Manslaughter), if intentional, or All Other Offenses, if not intentional | 09A or 90Z |
| Military Law Violations (AWOL, Desertion, etc.) | B | All Other Offenses | 90Z |
| Minor Assault | A | Assault Offenses (Simple Assault) or Human Trafficking | 13B, 64A, or 64B |
| Misappropriation | A | Embezzlement | 270 |
| Missing Person | - | (Not a criminal offense) |  |
| Molesting, Child | A | Sex Offenses (Criminal Sexual Contact) or Human Trafficking (Commercial Sex Acts) | 11D or 64A |
| Monopoly in Restraint of Trade | B | All Other Offenses | 90Z |
| Moonshining | A or B | Liquor Law Violations or Commerce Violations* | 90G, 61A |
| Motor Vehicle Theft | A | Motor Vehicle Theft | 240 |
| Murder | A | Homicide Offenses (Murder and Nonnegligent Manslaughter) | 09A |
| Narcotic Offenses | A | Drug/Narcotic Offenses (Drug/Narcotic Violations) | 35A |
| Neglect of Family | B | Family Offenses, Nonviolent | 90F |
| Negligent Manslaughter | A | Homicide Offenses (Negligent Manslaughter) | 09B |
| Nonpayment of Alimony | B | Family Offenses, Nonviolent (includes Contempt of Court for Nonpayment of Alimony) | 90F |
| Nonsupport | B | Family Offenses, Nonviolent | 90F |
| Numbers | A | Gambling Offenses (Betting/Wagering) | 39A |
| Obscene Communication | B | All Other Offenses | 90Z |
| Obscene Language, Use of | B | Disorderly Conduct | 90C |
| Obscene Material | A | Pornography/Obscene Material | 370 |
| Obscene Telephone Call | B | All Other Offenses | 90Z |
| Obstructing Criminal Investigation | B | All Other Offenses | 90Z |
| Obstructing Justice | B | All Other Offenses | 90Z |
| Obstructing Police Officer(s) | B | All Other Offenses | 90Z |
| Operating a House of Prostitution | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Pandering | A | Prostitution Offenses or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Paraphernalia Offenses, Drug | A | Drug/Narcotic Offenses | 35B |
| Paraphernalia Offenses, Gambling | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Parental Kidnapping | A | Kidnapping/Abduction | 100 |
| Parole Violation | B | All Other Offenses | 90Z |
| Patronizing a House of Prostitution | A | Prostitution Offenses (Purchasing Prostitution) or Human Trafficking (Commercial Sex Acts) | 40C or 64A |
| Patronizing a Prostitute | A | Prostitution Offenses (Purchasing Prostitution) or Human Trafficking (Commercial Sex Acts) | 40C or 64A |
| Perjury | B | All Other Offenses (Other offenses may have been committed, e.g., Bribery) or Perjury* | 90Z or 90M |
| Perjury, Subornation of | B | All Other Offenses (Other offenses may have been committed, e.g., Bribery, Extortion/Blackmail, or Intimidation) | 90Z |
| Pickpocket | A | Larceny/Theft Offenses (Pocket-picking) | 23A |
| Pimping | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Pocket-picking | A | Larceny/Theft Offenses (Pocket-picking) | 23A |
| Polygamy | B | All Other Offenses | 90Z |
| Pornography | A | Human Trafficking (Commercial Sex Acts) or Pornography/Obscene Material | 64A or 370 |
| Possession of Burglary Tools | B | All Other Offenses | 90Z |
| Possession of Drug Equipment | A | Drug/Narcotic Offenses (Drug Equipment Violations) | 35B |
| Possession of Gambling Equipment | A | Gambling Offenses (Gambling Equipment Violations) | 39C |
| Possession of Stolen Property | A | Stolen Property Offenses | 280 |
| Privacy, Invasion of | B | All Other Offenses | 90Z |
| Probation Violation | B | All Other Offenses | 90Z |
| Procurement Fraud | A | Fraud Offenses (False Pretenses/Swindle/Confidence Game) | 26A |
| Procuring for Prostitution | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Profanity | B | Disorderly Conduct | 90C |
| Prostitution | A | Prostitution Offenses (Prostitution) or Human Trafficking (Commercial Sex Acts) | 40A or 64A |
| Prostitution, Soliciting for | A | Prostitution Offenses (Assisting or Promoting Prostitution or Purchasing Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B, 40C, or 64A |
| Prostitution, Transporting Persons for | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking (Commercial Sex Acts) | 40B or 64A |
| Prowler | B | All Other Offenses | 90Z |
| Public Nuisance | B | Disorderly Conduct | 90C |
| Purse-snatching | A | Larceny/Theft Offenses (Purse-snatching) | 23B |
| Quarantine, Violation of | B | All Other Offenses | 90Z |
| Racketeering Influenced and Corrupt Organizations (RICO) | A or B | (Report predicate offenses, e.g., Arson, Aggravated Assault, Extortion/Blackmail, or Human Trafficking) | Depends on circumstances |
| Racketeering | A or B | (Classify same as substantive offenses, e.g., Bribery, Extortion/Blackmail, Human Trafficking, or Larceny/Theft Offenses) | Depends on circumstances |
| Rape | A | Sex Offenses (Rape) | 11A |
| Rape By Instrumentation* | A | Sex Offenses (Sexual Assault With An Object) | 11C *Converts to 11A |
| Rape, Statutory | A | Sex Offenses (Statutory Rape) | 36B |
| Receiving Stolen Property | A | Stolen Property Offenses | 280 |
| Reckless Endangerment | B | All Other Offenses | 90Z |
| Reckless Manslaughter (Non-Vehicular) | A | Homicide Offenses (Negligent Manslaughter) | 09B |
| Reckless Operation of Aircraft | B | All Other Offenses | 90Z |
| Release Violation, Conditional | B | All Other Offenses | 90Z |
| Release Violation, Mandatory | B | All Other Offenses | 90Z |
| Resisting Officer | A | Assault Offenses (Aggravated Assault or Simple Assault) | 13A or 13B |
| Restraint, Unlawful | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Revenue Law Violations | B | All Other Offenses | 90Z |
| Riot | B | Curfew/Loitering/Vagrancy Violations (Other offenses may have been committed, e.g., Arson or Destruction/Damage/Vandalism of Property) | 90Z <!-- VERIFY: the category column names Curfew/Loitering/Vagrancy Violations, whose code is 90B, but the code column prints 90Z, source line 3151 --> |
| Robbery | A | Robbery | 120 |
| Rout | B | All Other Offenses (Other offenses may have been committed) | 90Z |
| Sabotage | B | All Other Offenses (Other offenses may have been committed, e.g., Arson or Destruction/Damage/Vandalism of Property.) | 90Z |
| Sanitation Law Violations | B | All Other Offenses | 90Z |
| Scalping, Ticket(s) | B | All Other Offenses | 90Z |
| Sedition | B | All Other Offenses | 90Z |
| Seduction | A or B | Human Trafficking (Commercial Sex Acts), All Other Offenses | 64A, 90Z |
| Sex, Commercialized | A or B | Human Trafficking (Commercial Sex Acts), Prostitution Offenses, Pornography/Obscene Material, or All Other Offenses | 64A, 40A, 370, or 90Z (Depends on circumstances) |
| Sex Offenses | A | Sex Offenses (Rape, Sodomy, Sexual Assault With An Object, or Criminal Sexual Contact) | 11A-11D |
| Sex Offenses | A | Sex Offenses (Incest or Statutory Rape) | 36A or 36B |
| Sexual Assault With An Object* | A | Sex Offenses (Sexual Assault With An Object) | 11C *Converts to 11A |
| Shoplifting | A | Larceny/Theft Offenses (Shoplifting) | 23C |
| Simple Assault | A | Assault Offenses (Simple Assault) | 13B |
| Slander, Criminal | B | All Other Offenses | 90Z |
| Smuggling, Alien | A or B | Human Trafficking, All Other Offenses or Immigration Violations* | 64A, 64B, 90Z, 30A, 30B, 30C, 30D <!-- VERIFY: source prints "90Z. 30A" with a period, source line 3197 --> |
| Smuggling, Contraband | B | All Other Offenses (Other offenses may have been committed, e.g., Drug/Narcotic Offenses) | 90Z |
| Sodomy* | A | Sex Offenses (Sodomy) | 11B *Converts to 11A |
| Solicitation to Commit Felony | A or B | Classify as 90Z if Group A offense is involved unless it is an integral component of the Group A offense such as Human Trafficking or as Group B offense if Group B offense is involved | 64A, 64B, 90Z, or Other (Group B) Offense (Depends on circumstances) |
| Stalking | A | Assault Offenses (Intimidation) | 13C |
| Stolen Property—Buying, Receiving, or Possessing | A | Stolen Property Offenses | 280 |
| Stripping Motor Vehicle | A | Larceny/Theft Offenses (Theft of Motor Vehicle Parts or Accessories) | 23G |
| Strong-arm Robbery | A | Robbery | 120 |
| Subornation of Perjury | B | All Other Offenses (Other offenses may have been committed, e.g., Bribery, Extortion/Blackmail, or Intimidation) | 90Z |
| Suicide | - | (Not a criminal offense) |  |
| Suspicion | - | (Not a criminal offense) |  |
| Swindle | A | Fraud Offenses or Human Trafficking | 26A, 64A, or 64B |
| Tax Law Violations | A or B | All Other Offenses or Federal Liquor Offenses*, or Federal Tobacco Offenses* | 61A, 61B, or 90Z |
| Telephone Call, Threatening | A | Assault Offenses (Intimidation) | 13C |
| Telephone Fraud | A | Fraud Offenses (Wire Fraud) | 26E |
| Terrorism | A | Classify as substantive offense, e.g., Assault, Destruction/Damage/Vandalism of Property, or Murder | Depends on circumstances |
| Theft | A | Larceny/Theft Offenses | 23A-23H |
| Theft From a Building | A | Larceny/Theft Offenses (Theft From Building) | 23D |
| Theft From a Coin-Operated Machine or Device | A | Larceny/Theft Offenses (Theft From Coin-Operated Machine or Device) | 23E |
| Theft From a Motor Vehicle | A | Larceny/Theft Offenses (Theft From Motor Vehicle) | 23F |
| Theft of a Motor Vehicle | A | Motor Vehicle Theft | 240 |
| Theft of Motor Vehicle Parts or Accessories | A | Larceny/Theft Offenses (Theft of Motor Vehicle Parts or Accessories) | 23G |
| Theft of Vehicles or Equipment Other than Motor Vehicles | A | Larceny/Theft Offenses (All Other Larceny) | 23H |
| Threat to Commit | A or B | Classify as 90Z if Group A offense is involved or as Group B offense if Group B offense is involved | 90Z or Other (Group B) Offense (Depends on circumstances) |
| Threatening Behavior | A | Assault Offenses (Intimidation) | 13C |
| Threatening Conduct | A | Assault Offenses (Intimidation) | 13C |
| Threatening Gesture | A | Assault Offenses (Intimidation) | 13C |
| Threatening Telephone Call | A | Assault Offenses (Intimidation) | 13C |
| Threatening Words or Statement | A | Assault Offenses (Intimidation) | 13C |
| Threats | A | Assault Offenses (Intimidation) | 13C |
| Traffic Violations | A or B | Do not report except for DUI, DWI, Hit and Run, or Vehicular Manslaughter | 09A, 13A, 90D, or 90Z (Depends on circumstances) |
| Transmitting Wagering Information | A | Gambling Offenses (Operating/Promoting/Assisting Gambling) | 39B |
| Transporting Persons for Prostitution | A | Prostitution Offenses (Assisting or Promoting Prostitution) or Human Trafficking | 40B, 64A, or 64B |
| Treason | A | Treason Offense* | 101 |
| Trespass of Personal Property | B | All Other Offenses | 90Z |
| Trespass of Real Property | B | Trespass of Real Property | 90J |
| Unauthorized Use of a Motor Vehicle (no lawful access) | A | Motor Vehicle Theft | 240 |
| Unauthorized Use of a Motor Vehicle | A or B | Embezzlement (lawful access but the entrusted vehicle is misappropriated) or All Other Offenses (The unlawful taking of a vehicle for temporary use when prior authority has been granted) | 270 or 90Z |
| Unlawful Assembly | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Unlawful Entry | A | Burglary/Breaking and Entering | 220 |
| Unlawful Restraint | A | Human Trafficking or Kidnapping/Abduction | 64A, 64B, or 100 |
| Unlicensed Weapon | A | Weapon Law Violations | 520, 521, 522, 526 |
| Unregistered Weapon | A | Weapon Law Violations | 520, 521, 522, 526 |
| Uttering | A or B | Fraud Offenses (False Pretenses/Swindle/Confidence Game, Impersonation, or Welfare Fraud), or Counterfeiting/Forgery <!-- VERIFY: source prints "False Pretenses Swindle/Confidence Game" without the first slash; the category column names Impersonation but the code column lists 26B and 26F and not 26C, source line 3317 --> | 26A, 26B, 26D, 26F, or 250 (Depends on circumstances) |
| Vagabondage | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Vagrancy | B | Curfew/Loitering/Vagrancy Violations | 90B |
| Vandalism | A | Destruction/Damage/Vandalism of Property | 290 |
| Vehicular Manslaughter | A or B | Murder and Nonnegligent Manslaughter (if not accidental) or All Other Offenses (if accidental) | 09A or 90Z |
| Vice, Commercialized | A or B | Human Trafficking, Prostitution Offenses (Prostitution or Assisting or Promoting Prostitution), Gambling Offenses, Pornography/Obscene Material, or All Other Offenses | 64A, 40A, 40B, 370, 39A, 39B, 39C, 39D, or 90Z |
| Violation of Quarantine | B | All Other Offenses | 90Z |
| Violation of Restraining Order | B | All Other Offenses | 90Z |
| Wagering, Unlawful | A | Gambling Offenses (Betting/Wagering) | 39A |
| Weapon, Concealed | A | Weapon Law Violations or Violation of National Firearm Act of 1934* | 520 or 521 |
| Weapon, Unlicensed | A | Weapon Law Violations | 520, 521, 522, 526 |
| Weapon, Unregistered | A | Weapon Law Violations | 520, 521, 522, 526 |
| Weapon Law Violations | A | Weapon Law Violations | 520, 521, 522, 526 |
| Welfare Fraud | A | Fraud Offenses (Welfare Fraud) | 26D |
| Wire Fraud | A | Fraud Offenses (Wire Fraud) | 26E |
| Wiretapping, Illegal | B | All Other Offenses | 90Z |
